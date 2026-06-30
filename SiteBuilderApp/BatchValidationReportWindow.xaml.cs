using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class BatchValidationReportWindow : Window
    {
        private List<BatchResultViewModel> results = new List<BatchResultViewModel>();

        public BatchValidationReportWindow(List<Submission> submissions, OrganizationData data)
        {
            InitializeComponent();
            foreach (var s in submissions)
            {
                var student = data.Students.FirstOrDefault(st => st.Id == s.StudentId);
                var assignment = data.Assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
                results.Add(new BatchResultViewModel
                {
                    Submission = s,
                    StudentName = student?.FullName ?? "Unknown",
                    TaskTitle = assignment?.TaskTitle ?? "Unknown",
                    Report = "Ожидание проверки..."
                });
            }
            ResultsListBox.ItemsSource = results;
        }

        private void ResultsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = ResultsListBox.SelectedItem as BatchResultViewModel;
            if (selected != null)
            {
                SelectedInfoText.Text = $"{selected.StudentName} - {selected.TaskTitle}";
                ReportText.Text = selected.Report;
                ReportText.Foreground = selected.IsSuccess ? Brushes.DarkGreen : (selected.IsError ? Brushes.DarkRed : Brushes.Black);
                ViewFullReportBtn.Visibility = selected.FullReport != null ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        public void SetReport(string submissionId, string report, bool success, bool error, ValidationReport fullReport = null)
        {
            var item = results.FirstOrDefault(r => r.Submission.Id == submissionId);
            if (item != null)
            {
                item.Report = report;
                item.IsSuccess = success;
                item.IsError = error;
                item.FullReport = fullReport;
                item.StatusText = success ? "ГОТОВО (Успешно)" : (error ? "ГОТОВО (Ошибки)" : "ГОТОВО");
                
                // Refresh items list
                results = results.ToList();
                ResultsListBox.ItemsSource = results;

                // Refresh detail if selected
                if (ResultsListBox.SelectedItem == item)
                {
                    ReportText.Text = report;
                    ReportText.Foreground = success ? Brushes.DarkGreen : (error ? Brushes.DarkRed : Brushes.Black);
                    ViewFullReportBtn.Visibility = fullReport != null ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private void ViewFullReport_Click(object sender, RoutedEventArgs e)
        {
            var selected = ResultsListBox.SelectedItem as BatchResultViewModel;
            if (selected?.FullReport != null)
            {
                var reportWin = new ReportWindow(selected.FullReport);
                reportWin.Owner = this;
                reportWin.Show();
            }
        }

        private void PlagiarismCheck_Click(object sender, RoutedEventArgs e)
        {
            if (results.Count == 0 || results[0].Submission == null) return;

            // Group by StudentId AND AssignmentId to support multiple tasks in one check
            var uniqueResults = results.GroupBy(r => new { r.Submission.StudentId, r.Submission.AssignmentId })
                                       .Select(g => g.OrderByDescending(r => r.Submission.SubmittedAt).First())
                                       .ToList();

            var checkItems = uniqueResults.Select(r => new ProjectSelectionViewModel
            {
                AssignmentId = r.Submission.AssignmentId,
                AssignmentTitle = r.TaskTitle,
                StudentId = r.Submission.StudentId,
                StudentName = r.StudentName,
                Path = r.Submission.ProjectPath,
                IsSelected = true
            }).ToList();

            // Use "Массовая проверка" if multiple tasks are involved
            string taskTitle = uniqueResults.Select(r => r.Submission.AssignmentId).Distinct().Count() > 1 
                ? "Массовая проверка" 
                : uniqueResults[0].TaskTitle;

            var plagWin = new PlagiarismWindow("", checkItems, taskTitle);
            plagWin.Owner = this;
            plagWin.ShowDialog();
        }

        public void FinishBatch()
        {
            PlagiarismCheckBtn.Visibility = Visibility.Visible;
        }
    }

    public class BatchResultViewModel : System.ComponentModel.INotifyPropertyChanged
    {
        public Submission Submission { get; set; }
        public string StudentName { get; set; }
        public string TaskTitle { get; set; }
        
        private string _report;
        public string Report 
        { 
            get => _report; 
            set { _report = value; OnPropertyChanged(nameof(Report)); } 
        }

        private string _statusText = "В очереди";
        public string StatusText 
        { 
            get => _statusText; 
            set { _statusText = value; OnPropertyChanged(nameof(StatusText)); } 
        }

        private bool _isSuccess;
        public bool IsSuccess 
        { 
            get => _isSuccess; 
            set { _isSuccess = value; OnPropertyChanged(nameof(IsSuccess)); OnPropertyChanged(nameof(StatusColor)); } 
        }

        private bool _isError;
        public bool IsError 
        { 
            get => _isError; 
            set { _isError = value; OnPropertyChanged(nameof(IsError)); OnPropertyChanged(nameof(StatusColor)); } 
        }

        private ValidationReport _fullReport;
        public ValidationReport FullReport 
        { 
            get => _fullReport; 
            set { _fullReport = value; OnPropertyChanged(nameof(FullReport)); } 
        }

        public Brush StatusColor => IsSuccess ? Brushes.Green : (IsError ? Brushes.Red : Brushes.Gray);

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}
