using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace SiteBuilderApp
{
    public partial class ReportWindow : Window
    {
        private string _assignmentId;
        private string _projectPath;

        public ReportWindow(ValidationReport report, string assignmentId = null, string projectPath = null)
        {
            InitializeComponent();
            DataContext = report;
            _assignmentId = assignmentId;
            _projectPath = projectPath;

            if (!string.IsNullOrEmpty(_assignmentId))
                PlagBtn.Visibility = Visibility.Visible;

            // Явное управление видимостью кнопки лога на случай проблем с биндингом
            if (report != null && report.HasDetailedLog)
                ViewLogBtn.Visibility = Visibility.Visible;
            else
                ViewLogBtn.Visibility = Visibility.Collapsed;
        }

        private void Plagiarism_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_assignmentId)) return;
            var plagWin = new PlagiarismWindow(_assignmentId, new System.Collections.Generic.List<string> { _projectPath }, "Текущее задание");
            plagWin.Owner = this;
            plagWin.ShowDialog();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void ViewLog_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is ValidationReport report && !string.IsNullOrEmpty(report.DetailedLogPath))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(report.DetailedLogPath) { UseShellExecute = true });
                }
                catch (Exception ex) { MessageBox.Show($"Не удалось открыть лог: {ex.Message}"); }
            }
        }
    }

    public class ValidationReport
    {
        public string Title { get; set; } = "Отчет о проверке";
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public int TotalChecks { get; set; }
        public int PassedChecks { get; set; }
        public int FailedChecks { get; set; }
        public int WarningChecks { get; set; }
        public string DetailedLogPath { get; set; }
        
        [System.Text.Json.Serialization.JsonIgnore]
        public bool HasDetailedLog => !string.IsNullOrEmpty(DetailedLogPath);

        [System.Text.Json.Serialization.JsonIgnore]
        public double Score => TotalChecks > 0 ? (double)PassedChecks / TotalChecks * 100 : 0;

        [System.Text.Json.Serialization.JsonIgnore]
        public Brush ScoreColor => Score >= 80 ? Brushes.DarkGreen : Score >= 50 ? Brushes.DarkOrange : Brushes.Red;

        public List<ReportItem> Items { get; set; } = new List<ReportItem>();
    }

    public class ReportItem
    {
        public string Category { get; set; } // DOM, CSS, JS, PHP
        public string Message { get; set; }
        public string Status { get; set; } // ✅, ❌, ⚠️
        public string Details { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public Brush Color => Status == "✅" ? Brushes.DarkGreen : Status == "❌" ? Brushes.Red : Brushes.DarkOrange;
    }
}
