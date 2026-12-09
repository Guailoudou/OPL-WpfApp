using System.Windows;
using OPL_WpfApp.Utils;

namespace OPL_WpfApp.minui
{
    public partial class NoticeDialog : Window
    {
        public NoticeDialog(string title, string markdownContent)
        {
            InitializeComponent();
            Title = title;
            TitleText.Text = title;
            MarkdownViewer.Document = MarkdownRenderer.Render(markdownContent ?? string.Empty);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
