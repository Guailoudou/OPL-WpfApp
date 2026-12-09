using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using iNKORE.UI.WPF.Modern;

namespace OPL_WpfApp.Utils
{
    /// <summary>
    /// 轻量级原生 WPF Markdown 渲染器，生成支持浅色/深色主题动态刷新的 FlowDocument。
    /// </summary>
    internal static class MarkdownRenderer
    {
        private static readonly FontFamily BodyFont = new FontFamily("Segoe UI, Microsoft YaHei UI");
        private static readonly FontFamily CodeFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        private static readonly Regex HeadingRegex = new Regex(@"^\s{0,3}(#{1,6})\s+(.+?)\s*#*\s*$", RegexOptions.Compiled);
        private static readonly Regex HorizontalRuleRegex = new Regex(@"^\s{0,3}(?:(\*\s*){3,}|(-\s*){3,}|(_\s*){3,})$", RegexOptions.Compiled);
        private static readonly Regex FenceRegex = new Regex(@"^\s{0,3}(`{3,}|~{3,})(.*)$", RegexOptions.Compiled);
        private static readonly Regex UnorderedListRegex = new Regex(@"^(\s*)([-*+])\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex OrderedListRegex = new Regex(@"^(\s*)(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex TableSeparatorRegex = new Regex(@"^\s*\|?(?:\s*:?-{3,}:?\s*\|)+\s*:?-{3,}:?\s*\|?\s*$|^\s*\|?\s*:?-{3,}:?\s*\|?\s*$", RegexOptions.Compiled);
        private static readonly Regex BareUrlRegex = new Regex(@"^https?://[^\s<>\""'）)。，；！？]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static FlowDocument Render(string markdown, bool compactTrailingMargin = false)
        {
            var document = new FlowDocument
            {
                FontFamily = BodyFont,
                FontSize = 13.5,
                LineHeight = 23,
                PagePadding = compactTrailingMargin ? new Thickness(0) : new Thickness(0, 0, 6, 0),
                TextAlignment = TextAlignment.Left
            };
            document.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.TextFillColorPrimaryBrushKey);

            if (string.IsNullOrWhiteSpace(markdown))
                return document;

            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            ParseBlocks(lines, 0, lines.Length, document.Blocks, isInsideQuote: false);

            if (compactTrailingMargin && document.Blocks.LastBlock != null)
            {
                Thickness m = document.Blocks.LastBlock.Margin;
                document.Blocks.LastBlock.Margin = new Thickness(m.Left, m.Top, m.Right, 0);
            }

            return document;
        }

        private static void ParseBlocks(string[] lines, int start, int end, BlockCollection target, bool isInsideQuote)
        {
            int i = start;
            bool isFirst = true;

            while (i < end)
            {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // 1. Fenced code block
                Match fenceMatch = FenceRegex.Match(line);
                if (fenceMatch.Success)
                {
                    string fence = fenceMatch.Groups[1].Value;
                    char fenceChar = fence[0];
                    int fenceLen = fence.Length;
                    i++;

                    var codeBuilder = new StringBuilder();
                    while (i < end)
                    {
                        string trimmed = lines[i].Trim();
                        if (trimmed.Length >= fenceLen && IsAllChar(trimmed, fenceChar))
                        {
                            i++;
                            break;
                        }
                        if (codeBuilder.Length > 0)
                            codeBuilder.Append('\n');
                        codeBuilder.Append(lines[i]);
                        i++;
                    }

                    target.Add(CreateCodeBlock(codeBuilder.ToString(), isFirst));
                    isFirst = false;
                    continue;
                }

                // 2. ATX Heading
                Match headingMatch = HeadingRegex.Match(line);
                if (headingMatch.Success)
                {
                    int level = headingMatch.Groups[1].Value.Length;
                    string text = headingMatch.Groups[2].Value.Trim();
                    target.Add(CreateHeading(level, text, isFirst));
                    isFirst = false;
                    i++;
                    continue;
                }

                // 3. Horizontal rule
                if (HorizontalRuleRegex.IsMatch(line))
                {
                    target.Add(CreateHorizontalRule(isFirst));
                    isFirst = false;
                    i++;
                    continue;
                }

                // 4. Blockquote
                if (IsBlockquoteLine(line))
                {
                    var quoteLines = new List<string>();
                    while (i < end && IsBlockquoteLine(lines[i]))
                    {
                        quoteLines.Add(StripBlockquotePrefix(lines[i]));
                        i++;
                    }

                    var quoteSection = new Section
                    {
                        BorderThickness = new Thickness(3, 0, 0, 0),
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, isFirst ? 2 : 6, 0, 8)
                    };
                    quoteSection.SetResourceReference(Block.BorderBrushProperty, ThemeKeys.AccentFillColorDefaultBrushKey);
                    quoteSection.SetResourceReference(Block.BackgroundProperty, ThemeKeys.SubtleFillColorSecondaryBrushKey);
                    quoteSection.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.TextFillColorSecondaryBrushKey);

                    ParseBlocks(quoteLines.ToArray(), 0, quoteLines.Count, quoteSection.Blocks, isInsideQuote: true);
                    target.Add(quoteSection);
                    isFirst = false;
                    continue;
                }

                // 5. GFM Table
                if (i + 1 < end && line.Contains("|") && TableSeparatorRegex.IsMatch(lines[i + 1]))
                {
                    Table table = ParseTable(lines, ref i, end, isFirst);
                    target.Add(table);
                    isFirst = false;
                    continue;
                }

                // 6. Lists (unordered or ordered, supporting nesting)
                if (TryMatchListItem(line, out _, out _, out _, out _))
                {
                    List list = ParseList(lines, ref i, end, isFirst);
                    target.Add(list);
                    isFirst = false;
                    continue;
                }

                // 7. Paragraph (preserve single line breaks for legacy plain-text changelogs)
                var para = new Paragraph
                {
                    Margin = new Thickness(0, isFirst ? 0 : 2, 0, isInsideQuote ? 4 : 8)
                };
                bool firstLineInPara = true;
                while (i < end && !string.IsNullOrWhiteSpace(lines[i]) && !StartsBlockElement(lines, i, end))
                {
                    if (!firstLineInPara)
                        para.Inlines.Add(new LineBreak());

                    string content = lines[i].TrimEnd();
                    if (content.EndsWith("\\") && i + 1 < end)
                        content = content.Substring(0, content.Length - 1);

                    AppendInlines(para.Inlines, content);
                    firstLineInPara = false;
                    i++;
                }

                target.Add(para);
                isFirst = false;
            }
        }

        private static bool StartsBlockElement(string[] lines, int index, int end)
        {
            string line = lines[index];
            if (FenceRegex.IsMatch(line)) return true;
            if (HeadingRegex.IsMatch(line)) return true;
            if (HorizontalRuleRegex.IsMatch(line)) return true;
            if (IsBlockquoteLine(line)) return true;
            if (TryMatchListItem(line, out _, out _, out _, out _)) return true;
            if (index + 1 < end && line.Contains("|") && TableSeparatorRegex.IsMatch(lines[index + 1])) return true;
            return false;
        }

        private static Block CreateHeading(int level, string text, bool isFirst)
        {
            double fontSize;
            Thickness margin;
            switch (level)
            {
                case 1:
                    fontSize = 17.5;
                    margin = new Thickness(0, isFirst ? 0 : 14, 0, 10);
                    break;
                case 2:
                    fontSize = 15;
                    margin = new Thickness(0, isFirst ? 2 : 12, 0, 6);
                    break;
                case 3:
                    fontSize = 13.5;
                    margin = new Thickness(0, isFirst ? 2 : 10, 0, 4);
                    break;
                default:
                    fontSize = 13;
                    margin = new Thickness(0, isFirst ? 2 : 8, 0, 4);
                    break;
            }

            var para = new Paragraph
            {
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                LineHeight = fontSize + 7,
                Margin = margin
            };

            if (level == 1)
            {
                para.Padding = new Thickness(0, 0, 0, 6);
                para.BorderThickness = new Thickness(0, 0, 0, 1);
                para.SetResourceReference(Block.BorderBrushProperty, ThemeKeys.DividerStrokeColorDefaultBrushKey);
            }
            else if (level >= 5)
            {
                para.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.TextFillColorSecondaryBrushKey);
            }

            AppendInlines(para.Inlines, text);
            return para;
        }

        private static Block CreateCodeBlock(string code, bool isFirst)
        {
            var para = new Paragraph
            {
                FontFamily = CodeFont,
                FontSize = 12,
                LineHeight = 19,
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, isFirst ? 2 : 6, 0, 8),
                BorderThickness = new Thickness(1)
            };
            para.SetResourceReference(Block.BackgroundProperty, ThemeKeys.SubtleFillColorSecondaryBrushKey);
            para.SetResourceReference(Block.BorderBrushProperty, ThemeKeys.CardStrokeColorDefaultBrushKey);
            para.Inlines.Add(new Run(code));
            return para;
        }

        private static Block CreateHorizontalRule(bool isFirst)
        {
            var para = new Paragraph
            {
                FontSize = 1,
                LineHeight = 1,
                Margin = new Thickness(0, isFirst ? 4 : 10, 0, 10),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            para.SetResourceReference(Block.BorderBrushProperty, ThemeKeys.DividerStrokeColorDefaultBrushKey);
            return para;
        }

        private static List ParseList(string[] lines, ref int index, int end, bool isFirst)
        {
            TryMatchListItem(lines[index], out int baseIndent, out bool baseOrdered, out int startNumber, out _);
            var rootList = CreateList(baseOrdered, startNumber, isRoot: true, isFirst: isFirst, depth: 0);

            var listStack = new Stack<(List List, int Indent, bool Ordered)>();
            listStack.Push((rootList, baseIndent, baseOrdered));

            while (index < end)
            {
                string line = lines[index];
                if (string.IsNullOrWhiteSpace(line))
                {
                    // Peek ahead: if next non-empty line continues the list at >= baseIndent, keep going
                    int next = index + 1;
                    while (next < end && string.IsNullOrWhiteSpace(lines[next]))
                        next++;
                    if (next < end && TryMatchListItem(lines[next], out int nextIndent, out _, out _, out _) && nextIndent >= baseIndent)
                    {
                        index = next;
                        continue;
                    }
                    break;
                }

                if (!TryMatchListItem(line, out int indent, out bool ordered, out int num, out string content))
                {
                    // Indented continuation line of the current list item
                    if (indent >= 2 && listStack.Count > 0 && listStack.Peek().List.ListItems.LastListItem != null &&
                        !StartsBlockElement(lines, index, end))
                    {
                        ListItem lastItem = listStack.Peek().List.ListItems.LastListItem;
                        if (lastItem.Blocks.LastBlock is Paragraph lastPara)
                        {
                            lastPara.Inlines.Add(new LineBreak());
                            AppendInlines(lastPara.Inlines, line.Trim());
                        }
                        index++;
                        continue;
                    }
                    break;
                }

                // Pop deeper levels when indentation decreases
                while (listStack.Count > 1 && indent < listStack.Peek().Indent)
                    listStack.Pop();

                if (indent > listStack.Peek().Indent)
                {
                    var nested = CreateList(ordered, num, isRoot: false, isFirst: false, depth: listStack.Count);
                    ListItem parentItem = listStack.Peek().List.ListItems.LastListItem;
                    if (parentItem != null)
                        parentItem.Blocks.Add(nested);
                    else
                    {
                        var wrapperItem = new ListItem();
                        wrapperItem.Blocks.Add(nested);
                        listStack.Peek().List.ListItems.Add(wrapperItem);
                    }

                    listStack.Push((nested, indent, ordered));
                }
                else if (ordered != listStack.Peek().Ordered && listStack.Count == 1)
                {
                    // Root list switched between bullet and ordered -> stop so caller starts a fresh list
                    break;
                }

                // Task list support: - [x] / - [ ]
                if (content.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                    content = "☑ " + content.Substring(4);
                else if (content.StartsWith("[ ] ", StringComparison.Ordinal))
                    content = "☐ " + content.Substring(4);

                var itemPara = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                AppendInlines(itemPara.Inlines, content);
                listStack.Peek().List.ListItems.Add(new ListItem(itemPara));
                index++;
            }

            return rootList;
        }

        private static List CreateList(bool ordered, int startNumber, bool isRoot, bool isFirst, int depth)
        {
            var list = new List
            {
                MarkerOffset = 6,
                Padding = new Thickness(18, 0, 0, 0),
                Margin = isRoot
                    ? new Thickness(0, isFirst ? 2 : 4, 0, 8)
                    : new Thickness(0, 2, 0, 4)
            };

            if (ordered)
            {
                list.MarkerStyle = TextMarkerStyle.Decimal;
                list.StartIndex = startNumber > 0 ? startNumber : 1;
            }
            else
            {
                list.MarkerStyle = depth == 0 ? TextMarkerStyle.Disc : TextMarkerStyle.Circle;
            }

            return list;
        }

        private static Table ParseTable(string[] lines, ref int index, int end, bool isFirst)
        {
            string[] headers = SplitTableRow(lines[index]);
            TextAlignment[] alignments = ParseTableAlignments(lines[index + 1], headers.Length);
            index += 2;

            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, isFirst ? 2 : 6, 0, 10),
                BorderThickness = new Thickness(1)
            };
            table.SetResourceReference(Block.BorderBrushProperty, ThemeKeys.CardStrokeColorDefaultBrushKey);

            for (int c = 0; c < headers.Length; c++)
                table.Columns.Add(new TableColumn());

            var rowGroup = new TableRowGroup();
            table.RowGroups.Add(rowGroup);

            // Header row
            var headerRow = new TableRow { FontWeight = FontWeights.SemiBold };
            headerRow.SetResourceReference(TableRow.BackgroundProperty, ThemeKeys.SubtleFillColorSecondaryBrushKey);
            for (int c = 0; c < headers.Length; c++)
                headerRow.Cells.Add(CreateTableCell(headers[c], alignments[c], isHeader: true));
            rowGroup.Rows.Add(headerRow);

            // Body rows
            while (index < end && !string.IsNullOrWhiteSpace(lines[index]) && lines[index].Contains("|"))
            {
                string[] cells = SplitTableRow(lines[index]);
                var row = new TableRow();
                for (int c = 0; c < headers.Length; c++)
                {
                    string text = c < cells.Length ? cells[c] : string.Empty;
                    row.Cells.Add(CreateTableCell(text, alignments[c], isHeader: false));
                }
                rowGroup.Rows.Add(row);
                index++;
            }

            return table;
        }

        private static TableCell CreateTableCell(string text, TextAlignment alignment, bool isHeader)
        {
            var para = new Paragraph
            {
                Margin = new Thickness(0),
                TextAlignment = alignment
            };
            AppendInlines(para.Inlines, text.Trim());

            var cell = new TableCell(para)
            {
                Padding = new Thickness(8, 5, 8, 5),
                BorderThickness = new Thickness(0, 0, 0, isHeader ? 1 : 0.5)
            };
            cell.SetResourceReference(TableCell.BorderBrushProperty, ThemeKeys.DividerStrokeColorDefaultBrushKey);
            return cell;
        }

        private static string[] SplitTableRow(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("|")) trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith("|")) trimmed = trimmed.Substring(0, trimmed.Length - 1);

            var cells = new List<string>();
            var current = new StringBuilder();
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
                {
                    current.Append('|');
                    i++;
                }
                else if (trimmed[i] == '|')
                {
                    cells.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(trimmed[i]);
                }
            }
            cells.Add(current.ToString().Trim());
            return cells.ToArray();
        }

        private static TextAlignment[] ParseTableAlignments(string separatorLine, int colCount)
        {
            string[] cols = SplitTableRow(separatorLine);
            var alignments = new TextAlignment[colCount];
            for (int i = 0; i < colCount; i++)
            {
                string spec = i < cols.Length ? cols[i].Trim() : string.Empty;
                bool left = spec.StartsWith(":");
                bool right = spec.EndsWith(":");
                if (left && right)
                    alignments[i] = TextAlignment.Center;
                else if (right)
                    alignments[i] = TextAlignment.Right;
                else
                    alignments[i] = TextAlignment.Left;
            }
            return alignments;
        }

        private static void AppendInlines(InlineCollection target, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            var plain = new StringBuilder();
            int i = 0;

            void FlushPlain()
            {
                if (plain.Length > 0)
                {
                    target.Add(new Run(plain.ToString()));
                    plain.Clear();
                }
            }

            while (i < text.Length)
            {
                char ch = text[i];

                // 1. Escaped punctuation
                if (ch == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
                {
                    plain.Append(text[i + 1]);
                    i += 2;
                    continue;
                }

                // 2. Inline code (`...` or ``...``)
                if (ch == '`')
                {
                    int tickCount = 1;
                    while (i + tickCount < text.Length && text[i + tickCount] == '`')
                        tickCount++;

                    string closing = new string('`', tickCount);
                    int closeIdx = text.IndexOf(closing, i + tickCount, StringComparison.Ordinal);
                    if (closeIdx > i + tickCount)
                    {
                        FlushPlain();
                        string code = text.Substring(i + tickCount, closeIdx - (i + tickCount));
                        if (code.Length >= 2 && code[0] == ' ' && code[code.Length - 1] == ' ')
                            code = code.Substring(1, code.Length - 2);

                        var codeSpan = new Span(new Run(code))
                        {
                            FontFamily = CodeFont,
                            FontSize = 12
                        };
                        codeSpan.SetResourceReference(TextElement.BackgroundProperty, ThemeKeys.SubtleFillColorSecondaryBrushKey);
                        target.Add(codeSpan);
                        i = closeIdx + tickCount;
                        continue;
                    }
                }

                // 3. Markdown link [label](url)
                if (ch == '[')
                {
                    int closeBracket = FindMatchingBracket(text, i);
                    if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                    {
                        int closeParen = text.IndexOf(')', closeBracket + 2);
                        if (closeParen > closeBracket + 2)
                        {
                            string label = text.Substring(i + 1, closeBracket - i - 1);
                            string url = text.Substring(closeBracket + 2, closeParen - (closeBracket + 2)).Trim();
                            if (TryCreateSafeHttpUri(url, out Uri uri))
                            {
                                FlushPlain();
                                target.Add(CreateHyperlink(label, uri, parseLabelInlines: true));
                                i = closeParen + 1;
                                continue;
                            }
                        }
                    }
                }

                // 4. Bare http(s) URL
                if ((ch == 'h' || ch == 'H') &&
                    (text.IndexOf("https://", i, StringComparison.OrdinalIgnoreCase) == i ||
                     text.IndexOf("http://", i, StringComparison.OrdinalIgnoreCase) == i))
                {
                    Match urlMatch = BareUrlRegex.Match(text.Substring(i));
                    if (urlMatch.Success)
                    {
                        string rawUrl = urlMatch.Value.TrimEnd('.', ',', ';', ':', '!', '?');
                        if (TryCreateSafeHttpUri(rawUrl, out Uri uri))
                        {
                            FlushPlain();
                            target.Add(CreateHyperlink(rawUrl, uri, parseLabelInlines: false));
                            i += rawUrl.Length;
                            continue;
                        }
                    }
                }

                // 5. Bold + Italic (***text***)
                if (MatchDelimited(text, i, "***", requireWordBoundary: false, out int closeBi))
                {
                    FlushPlain();
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, text.Substring(i + 3, closeBi - (i + 3)));
                    target.Add(new Bold(italic));
                    i = closeBi + 3;
                    continue;
                }

                // 6. Bold (**text** or __text__)
                if (MatchDelimited(text, i, "**", requireWordBoundary: false, out int closeBold))
                {
                    FlushPlain();
                    var bold = new Bold();
                    AppendInlines(bold.Inlines, text.Substring(i + 2, closeBold - (i + 2)));
                    target.Add(bold);
                    i = closeBold + 2;
                    continue;
                }
                if (MatchDelimited(text, i, "__", requireWordBoundary: true, out int closeBoldUnder))
                {
                    FlushPlain();
                    var bold = new Bold();
                    AppendInlines(bold.Inlines, text.Substring(i + 2, closeBoldUnder - (i + 2)));
                    target.Add(bold);
                    i = closeBoldUnder + 2;
                    continue;
                }

                // 7. Strikethrough (~~text~~)
                if (MatchDelimited(text, i, "~~", requireWordBoundary: false, out int closeStrike))
                {
                    FlushPlain();
                    var strike = new Span { TextDecorations = TextDecorations.Strikethrough };
                    AppendInlines(strike.Inlines, text.Substring(i + 2, closeStrike - (i + 2)));
                    target.Add(strike);
                    i = closeStrike + 2;
                    continue;
                }

                // 8. Italic (*text* or _text_)
                if (MatchDelimited(text, i, "*", requireWordBoundary: false, out int closeItalic))
                {
                    FlushPlain();
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, text.Substring(i + 1, closeItalic - (i + 1)));
                    target.Add(italic);
                    i = closeItalic + 1;
                    continue;
                }
                if (MatchDelimited(text, i, "_", requireWordBoundary: true, out int closeItalicUnder))
                {
                    FlushPlain();
                    var italic = new Italic();
                    AppendInlines(italic.Inlines, text.Substring(i + 1, closeItalicUnder - (i + 1)));
                    target.Add(italic);
                    i = closeItalicUnder + 1;
                    continue;
                }

                plain.Append(ch);
                i++;
            }

            FlushPlain();
        }

        private static Hyperlink CreateHyperlink(string label, Uri uri, bool parseLabelInlines)
        {
            var link = new Hyperlink
            {
                NavigateUri = uri,
                ToolTip = uri.AbsoluteUri,
                Cursor = Cursors.Hand
            };
            link.SetResourceReference(TextElement.ForegroundProperty, ThemeKeys.AccentTextFillColorPrimaryBrushKey);

            if (parseLabelInlines)
                AppendInlines(link.Inlines, label);
            else
                link.Inlines.Add(new Run(label));

            link.RequestNavigate += (s, e) =>
            {
                e.Handled = true;
                try
                {
                    if (e.Uri != null && (e.Uri.Scheme == Uri.UriSchemeHttp || e.Uri.Scheme == Uri.UriSchemeHttps))
                    {
                        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log($"[警告] 打开链接失败：{ex.Message}", "警告");
                }
            };
            return link;
        }

        private static bool MatchDelimited(string text, int start, string delimiter, bool requireWordBoundary, out int closeIndex)
        {
            closeIndex = -1;
            int dLen = delimiter.Length;
            if (start + dLen >= text.Length ||
                string.Compare(text, start, delimiter, 0, dLen, StringComparison.Ordinal) != 0)
                return false;

            if (requireWordBoundary && start > 0 && IsAsciiWordChar(text[start - 1]))
                return false;

            // Opening delimiter must not be followed by whitespace
            if (char.IsWhiteSpace(text[start + dLen]))
                return false;

            int searchFrom = start + dLen;
            while (searchFrom < text.Length)
            {
                int found = text.IndexOf(delimiter, searchFrom, StringComparison.Ordinal);
                if (found < 0)
                    return false;

                // Ensure closing delimiter is not preceded by whitespace or backslash
                if (found > start + dLen &&
                    !char.IsWhiteSpace(text[found - 1]) &&
                    text[found - 1] != '\\')
                {
                    int after = found + dLen;
                    if (!requireWordBoundary || after >= text.Length || !IsAsciiWordChar(text[after]))
                    {
                        closeIndex = found;
                        return true;
                    }
                }

                searchFrom = found + 1;
            }

            return false;
        }

        private static int FindMatchingBracket(string text, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length)
                {
                    i++;
                    continue;
                }
                if (text[i] == '[') depth++;
                else if (text[i] == ']')
                {
                    depth--;
                    if (depth == 0)
                        return i;
                }
            }
            return -1;
        }

        private static bool TryMatchListItem(string line, out int indent, out bool ordered, out int number, out string content)
        {
            Match u = UnorderedListRegex.Match(line);
            if (u.Success)
            {
                indent = CountIndent(u.Groups[1].Value);
                ordered = false;
                number = 0;
                content = u.Groups[3].Value.Trim();
                return true;
            }

            Match o = OrderedListRegex.Match(line);
            if (o.Success)
            {
                indent = CountIndent(o.Groups[1].Value);
                ordered = true;
                int.TryParse(o.Groups[2].Value, out number);
                content = o.Groups[3].Value.Trim();
                return true;
            }

            indent = CountLeadingIndent(line);
            ordered = false;
            number = 0;
            content = null;
            return false;
        }

        private static int CountIndent(string whitespace)
        {
            int count = 0;
            foreach (char c in whitespace)
                count += c == '\t' ? 4 : 1;
            return count;
        }

        private static int CountLeadingIndent(string line)
        {
            int count = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == ' ') count++;
                else if (line[i] == '\t') count += 4;
                else break;
            }
            return count;
        }

        private static bool IsBlockquoteLine(string line)
        {
            int i = 0;
            while (i < line.Length && i < 3 && line[i] == ' ') i++;
            return i < line.Length && line[i] == '>';
        }

        private static string StripBlockquotePrefix(string line)
        {
            int idx = line.IndexOf('>');
            if (idx < 0) return line;
            int next = idx + 1;
            if (next < line.Length && line[next] == ' ')
                next++;
            return line.Substring(next);
        }

        private static bool TryCreateSafeHttpUri(string url, out Uri uri)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return true;

            uri = null;
            return false;
        }

        private static bool IsAllChar(string s, char c)
        {
            for (int i = 0; i < s.Length; i++)
                if (s[i] != c) return false;
            return true;
        }

        private static bool IsAsciiWordChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }

        private static bool IsEscapable(char c)
        {
            return "\\`*_{}[]()#+-.!~|".IndexOf(c) >= 0;
        }
    }

    /// <summary>
    /// 允许在 XAML DataTemplate 中直接绑定 Markdown 文本到 FlowDocumentScrollViewer，
    /// 并在嵌入式无滚动条模式下自动将鼠标滚轮事件透传给外层 ScrollViewer。
    /// </summary>
    public static class MarkdownViewerBehavior
    {
        public static readonly DependencyProperty MarkdownProperty = DependencyProperty.RegisterAttached(
            "Markdown",
            typeof(string),
            typeof(MarkdownViewerBehavior),
            new PropertyMetadata(null, OnMarkdownChanged));

        public static string GetMarkdown(DependencyObject obj) => (string)obj.GetValue(MarkdownProperty);
        public static void SetMarkdown(DependencyObject obj, string value) => obj.SetValue(MarkdownProperty, value);

        public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
            "Compact",
            typeof(bool),
            typeof(MarkdownViewerBehavior),
            new PropertyMetadata(false, OnMarkdownChanged));

        public static bool GetCompact(DependencyObject obj) => (bool)obj.GetValue(CompactProperty);
        public static void SetCompact(DependencyObject obj, bool value) => obj.SetValue(CompactProperty, value);

        public static readonly DependencyProperty BubbleMouseWheelProperty = DependencyProperty.RegisterAttached(
            "BubbleMouseWheel",
            typeof(bool),
            typeof(MarkdownViewerBehavior),
            new PropertyMetadata(false, OnBubbleMouseWheelChanged));

        public static bool GetBubbleMouseWheel(DependencyObject obj) => (bool)obj.GetValue(BubbleMouseWheelProperty);
        public static void SetBubbleMouseWheel(DependencyObject obj, bool value) => obj.SetValue(BubbleMouseWheelProperty, value);

        private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is FlowDocumentScrollViewer viewer))
                return;

            bool compact = GetCompact(viewer);
            viewer.Document = MarkdownRenderer.Render(GetMarkdown(viewer) ?? string.Empty, compactTrailingMargin: compact);
        }

        private static void OnBubbleMouseWheelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is UIElement element))
                return;

            element.PreviewMouseWheel -= OnEmbeddedPreviewMouseWheel;
            if (e.NewValue is bool enabled && enabled)
                element.PreviewMouseWheel += OnEmbeddedPreviewMouseWheel;
        }

        private static void OnEmbeddedPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || !(sender is DependencyObject source))
                return;

            DependencyObject current = VisualTreeHelper.GetParent(source);
            UIElement firstParent = null;
            ScrollViewer ancestorScrollViewer = null;
            while (current != null)
            {
                if (firstParent == null && current is UIElement uiElement)
                    firstParent = uiElement;
                if (current is ScrollViewer sv)
                {
                    ancestorScrollViewer = sv;
                    break;
                }
                current = VisualTreeHelper.GetParent(current);
            }

            if (firstParent == null)
                return;

            e.Handled = true;
            var bubbleEvent = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = firstParent
            };
            firstParent.RaiseEvent(bubbleEvent);

            if (!bubbleEvent.Handled && ancestorScrollViewer != null)
            {
                double target = ancestorScrollViewer.VerticalOffset - e.Delta * 0.4;
                if (target < 0) target = 0;
                else if (target > ancestorScrollViewer.ScrollableHeight) target = ancestorScrollViewer.ScrollableHeight;
                ancestorScrollViewer.ScrollToVerticalOffset(target);
            }
        }
    }
}
