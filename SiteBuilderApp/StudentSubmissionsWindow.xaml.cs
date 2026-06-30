using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class StudentSubmissionsWindow : Window
    {
        private string _activeProjectPath;

        public StudentSubmissionsWindow(string activeProjectPath = null)
        {
            _activeProjectPath = activeProjectPath;
            InitializeComponent();
            LoadHistory();
        }

        private void LoadHistory()
        {
            if (UserSession.CurrentStudent == null) return;

            var settings = SettingsManager.Load();
            var data = OrganizationRepository.Load(settings);
            var submissions = OrganizationRepository.GetSubmissionsForStudent(data, UserSession.CurrentStudent.Id);

            var vms = submissions.Select(s => new StudentSubmissionViewModel(s, data)).ToList();
            
            var collectionView = System.Windows.Data.CollectionViewSource.GetDefaultView(vms);
            collectionView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("AssignmentCategory"));
            
            HistoryListBox.ItemsSource = collectionView;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Reply_Click(object sender, RoutedEventArgs e)
        {
            var vm = (sender as System.Windows.Controls.Button)?.DataContext as StudentSubmissionViewModel;
            if (vm == null) return;

            var dialog = new SubmitProjectDialog();
            dialog.Owner = this;
            if (dialog.ShowDialog() == true)
            {
                var settings = SettingsManager.Load();
                var data = OrganizationRepository.Load(settings);
                
                // Use the active project path if it belongs to the same task, or stick to submission path
                string projectPathToUse = vm.Submission.ProjectPath;
                if (!string.IsNullOrEmpty(_activeProjectPath))
                {
                    // Basic heuristic: if active project is for this assignment, use it
                    projectPathToUse = _activeProjectPath;
                }

                // Create attachments folder if needed
                string projectAttachmentsDir = System.IO.Path.Combine(projectPathToUse, "Attachments");
                if (!System.IO.Directory.Exists(projectAttachmentsDir))
                    System.IO.Directory.CreateDirectory(projectAttachmentsDir);

                var finalAttachments = new List<TaskAttachment>();
                foreach (var att in dialog.Attachments)
                {
                    string destFile = System.IO.Path.Combine(projectAttachmentsDir, att.FileName);
                    try
                    {
                        System.IO.File.Copy(att.RelativePath, destFile, true);
                        finalAttachments.Add(new TaskAttachment 
                        { 
                            FileName = att.FileName, 
                            RelativePath = System.IO.Path.Combine("Attachments", att.FileName) 
                        });
                    }
                    catch (Exception ex) { MessageBox.Show($"Ошибка копирования файла {att.FileName}: {ex.Message}"); }
                }

                // Create Managed Project Copy
                string submissionsRoot = settings.SubmissionsRootPath;
                if (string.IsNullOrEmpty(submissionsRoot))
                    submissionsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Submissions");

                string submissionDateName = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string studentSubPath = Path.Combine(submissionsRoot, vm.Submission.AssignmentId, UserSession.CurrentStudent.Id, submissionDateName);

                try
                {
                    IOUtils.CopyDirectory(projectPathToUse, studentSubPath);
                    projectPathToUse = studentSubPath;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка архивации проекта: {ex.Message}\nБудет использован путь: {projectPathToUse}");
                }

                var msg = new SubmissionMessage
                {
                    AuthorId = UserSession.CurrentStudent.Id,
                    AuthorName = UserSession.CurrentStudent.FullName,
                    AuthorRole = "Student",
                    Text = dialog.Comment,
                    Timestamp = DateTime.Now.ToString("o"),
                    ProjectPath = projectPathToUse,
                    Attachments = finalAttachments
                };

                vm.Submission.History.Add(msg);
                vm.Submission.Status = "Resubmitted";
                vm.Submission.SubmittedAt = DateTime.Now.ToString("o");
                vm.Submission.IsReadByTeacher = false;
                vm.Submission.ProjectPath = projectPathToUse;

                OrganizationRepository.SaveSubmission(settings, vm.Submission);
                LoadHistory();
                MessageBox.Show("Ваш ответ отправлен.");
            }
        }

        private void ViewReport_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is StudentSubmissionMessageViewModel mvm)
            {
                if (System.IO.File.Exists(mvm.Message.ValidationReportPath))
                {
                    string content = System.IO.File.ReadAllText(mvm.Message.ValidationReportPath);
                    if (mvm.Message.ValidationReportPath.EndsWith(".json"))
                    {
                        try
                        {
                            var report = System.Text.Json.JsonSerializer.Deserialize<ValidationReport>(content);
                            if (report != null)
                            {
                                var reportWin = new ReportWindow(report);
                                reportWin.Owner = this;
                                reportWin.Show();
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("Ошибка разбора JSON отчёта: " + ex.Message);
                        }
                    }

                    var reportWindow = new ValidationResultWindow(content);
                    reportWindow.Owner = this;
                    reportWindow.ShowDialog();
                }
                else
                {
                    MessageBox.Show("Файл отчёта не найден.");
                }
            }
        }

        private void DownloadAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is TaskAttachment att)
            {
                // We need to find the submission this message belongs to. 
                // A bit tricky from here, so we'll look for the project path in the database or via Parent UI
                var settings = SettingsManager.Load();
                var data = OrganizationRepository.Load(settings);
                var studentSubmissions = OrganizationRepository.GetSubmissionsForStudent(data, UserSession.CurrentStudent?.Id);
                
                // Find submission that contains this attachment in history
                var sub = studentSubmissions.FirstOrDefault(s => s.History.Any(h => h.Attachments != null && h.Attachments.Any(a => a.FileName == att.FileName && a.RelativePath == att.RelativePath)));
                if (sub != null)
                {
                    string fullPath = System.IO.Path.Combine(sub.ProjectPath, att.RelativePath);
                    if (System.IO.File.Exists(fullPath))
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true }); }
                        catch (Exception ex) { MessageBox.Show("Не удалось открыть файл: " + ex.Message); }
                    }
                    else MessageBox.Show("Файл не найден.");
                }
            }
        }
    }

    public class StudentSubmissionViewModel
    {
        public Submission Submission { get; }
        public string TaskTitle { get; }
        public string AssignmentCategory { get; }
        public string SubmittedAtStr { get; }
        public string StatusText { get; }
        public Brush StatusColor { get; }
        public List<StudentSubmissionMessageViewModel> History { get; }

        public StudentSubmissionViewModel(Submission s, OrganizationData data)
        {
            Submission = s;
            var assignment = data.Assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
            TaskTitle = assignment?.TaskTitle ?? "—";
            AssignmentCategory = assignment != null ? OrganizationRepository.GetGroupName(data, assignment.GroupId) : "Прочие задачи";

            if (DateTime.TryParse(s.SubmittedAt, out var dt))
                SubmittedAtStr = dt.ToString("g");
            else
                SubmittedAtStr = s.SubmittedAt;

            History = s.History
                .Where(m => !m.IsInternal)
                .Select(m => new StudentSubmissionMessageViewModel(m)).ToList();

            switch (s.Status)
            {
                case "Sent":
                    StatusText = "ОТПРАВЛЕНО";
                    StatusColor = Brushes.Gray;
                    break;
                case "Checked":
                    StatusText = "ПРОВЕРЕНО";
                    StatusColor = Brushes.Green;
                    break;
                case "Resubmitted":
                    StatusText = "ПЕРЕСДАНО";
                    StatusColor = Brushes.Orange;
                    break;
                default:
                    StatusText = s.Status.ToUpper();
                    StatusColor = Brushes.Blue;
                    break;
            }
        }
    }

    public class StudentSubmissionMessageViewModel
    {
        public SubmissionMessage Message { get; }
        public string TimestampStr { get; }
        public Brush BackgroundBrush => Message.AuthorRole == "Student" ? new SolidColorBrush(Color.FromRgb(248, 249, 250)) : new SolidColorBrush(Color.FromRgb(227, 242, 253));
        public string AuthorName => Message.AuthorName;
        public string Text => Message.Text;
        public Visibility HasAttachmentsVisibility => (Message.Attachments?.Count > 0 || !string.IsNullOrEmpty(Message.ProjectPath)) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ReportVisibility => (!Message.IsInternal && !string.IsNullOrEmpty(Message.ValidationReportPath)) ? Visibility.Visible : Visibility.Collapsed;

        public StudentSubmissionMessageViewModel(SubmissionMessage m)
        {
            Message = m;
            if (DateTime.TryParse(m.Timestamp, out var dt))
                TimestampStr = dt.ToString("g");
            else
                TimestampStr = m.Timestamp;
        }
    }
}
