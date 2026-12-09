using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace OPL_WpfApp.Utils
{
    /// <summary>
    /// 线程安全的日志工具类 - 同时输出到有界 UI 缓冲区和日志文件（最新日志在底部）
    /// </summary>
    public class Logger
    {
        private const int MaxUiLines = 1500;

        private static readonly object FileLock = new object();
        private static readonly object UiLock = new object();
        private static readonly LinkedList<string> UiLines = new LinkedList<string>();

        private static TextBox _output;
        private static int _uiFlushScheduled;
        private static volatile bool _autoScroll = true;
        private static string _logFilePath =
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "opl.log");

        public static bool AutoScroll => _autoScroll;

        public static void SetAutoScroll(bool enabled)
        {
            _autoScroll = enabled;
            if (enabled)
            {
                TextBox target = _output;
                if (target != null)
                {
                    target.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ScrollToBottom(target)));
                }
            }
        }

        public Logger(TextBox output, bool useOplLog = true)
        {
            _output = output;
            _autoScroll = true;
            if (_output != null)
            {
                _output.FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
                _output.IsVisibleChanged += (s, e) =>
                {
                    if (_autoScroll && _output.IsVisible)
                        _output.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ScrollToBottom(_output)));
                };
            }

            _logFilePath = useOplLog
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "opl.log")
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "openp2p.log");

            Log("----- OPENP2P Launcher by Guailoudou -----");
        }

        public static void Log(string message)
        {
            Log(message, null);
        }

        public static void Log(string message, string level)
        {
            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string cleanMessage = (message ?? string.Empty).TrimEnd('\r', '\n');
            string line = string.IsNullOrEmpty(level)
                ? $"[{timestamp}]{cleanMessage}"
                : $"[{timestamp}][{level}]{cleanMessage}";

            try
            {
                AppendTextToFile(_logFilePath, line + Environment.NewLine);
                AppendUiLine(line);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Error: " + ex.Message);
            }
        }

        /// <summary>
        /// 将一行文本追加到界面日志底部（线程安全、自动裁剪最大行数并合并 UI 刷新）
        /// </summary>
        public static void AppendUiLine(string line)
        {
            if (line == null)
                return;

            string normalized = line.TrimEnd('\r', '\n');
            lock (UiLock)
            {
                UiLines.AddLast(normalized);
                while (UiLines.Count > MaxUiLines)
                    UiLines.RemoveFirst();
            }

            ScheduleUiFlush();
        }

        private static void ScheduleUiFlush()
        {
            TextBox target = _output;
            if (target == null)
                return;

            if (Interlocked.CompareExchange(ref _uiFlushScheduled, 1, 0) != 0)
                return;

            try
            {
                target.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    Interlocked.Exchange(ref _uiFlushScheduled, 0);
                    FlushUiBuffer(target);
                }));
            }
            catch
            {
                Interlocked.Exchange(ref _uiFlushScheduled, 0);
            }
        }

        private static void FlushUiBuffer(TextBox target)
        {
            if (target == null)
                return;

            string snapshot;
            lock (UiLock)
            {
                var sb = new StringBuilder(UiLines.Count * 64);
                foreach (string item in UiLines)
                    sb.AppendLine(item);
                snapshot = sb.ToString();
            }

            ScrollViewer viewer = GetScrollViewer(target);
            double savedOffset = viewer != null ? viewer.VerticalOffset : 0;

            target.Text = snapshot;

            if (_autoScroll)
            {
                ScrollToBottom(target, viewer);
            }
            else if (viewer != null)
            {
                viewer.ScrollToVerticalOffset(savedOffset);
            }
        }

        private static ScrollViewer GetScrollViewer(TextBox target)
        {
            return target?.Template?.FindName("PART_ContentHost", target) as ScrollViewer;
        }

        private static void ScrollToBottom(TextBox target, ScrollViewer viewer = null)
        {
            if (target == null)
                return;

            ScrollViewer sv = viewer ?? GetScrollViewer(target);
            if (sv != null)
                sv.ScrollToEnd();
            else
                target.ScrollToEnd();
        }

        public static void AppendTextToFile(string absolutePath, string content)
        {
            lock (FileLock)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(absolutePath));
                    using (var writer = new StreamWriter(absolutePath, append: true, encoding: Encoding.UTF8))
                    {
                        writer.Write(content);
                    }
                }
                catch (Exception ex)
                {
                    // 回退写入 opl.log
                    string fallbackPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "opl.log");
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(fallbackPath));
                        using (var writer = new StreamWriter(fallbackPath, append: true, encoding: Encoding.UTF8))
                        {
                            writer.Write($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}][Logger错误]{ex.Message}{Environment.NewLine}");
                        }
                    }
                    catch { }
                }
            }
        }
    }

    /// <summary>
    /// 更新日志显示工具 - 将文本显示在指定 TextBox 中
    /// </summary>
    public class Uplog
    {
        private static TextBox _output;

        public Uplog(TextBox output)
        {
            _output = output;
        }

        public static void Log(string message)
        {
            TextBox target = _output;
            if (target == null)
                return;

            if (target.Dispatcher.CheckAccess())
                target.Text = message;
            else
                target.Dispatcher.BeginInvoke(new Action(() => target.Text = message));
        }
    }
}
