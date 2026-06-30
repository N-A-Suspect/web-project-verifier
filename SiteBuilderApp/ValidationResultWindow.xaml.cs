using System.Windows;

namespace SiteBuilderApp
{
    public partial class ValidationResultWindow : Window
    {
        private string _assignmentId;
        private string _projectPath;

        public ValidationResultWindow(string reportText, string assignmentId = null, string projectPath = null)
        {
            InitializeComponent();
            ReportTextBox.Text = reportText;
            _assignmentId = assignmentId;
            _projectPath = projectPath;

            if (!string.IsNullOrEmpty(_assignmentId))
            {
                PlagiarismBtn.Visibility = Visibility.Visible;
            }
        }

        private void Plagiarism_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_assignmentId)) return;

            var plagWin = new PlagiarismWindow(_assignmentId, new System.Collections.Generic.List<string> { _projectPath }, "Текущее задание");
            plagWin.Owner = this;
            plagWin.ShowDialog();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
