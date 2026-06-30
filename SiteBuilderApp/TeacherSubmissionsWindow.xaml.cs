using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class TeacherSubmissionsWindow : Window
    {
        private AppSettings settings;
        private OrganizationData data;
        private List<SubmissionViewModel> viewModels;
        public Submission ResultSubmission { get; private set; }
        public string RequestedProjectPath { get; private set; }
        public bool RequestedProjectOpen { get; private set; }
        public List<Submission> BatchSubmissions { get; private set; }
        public bool RequestedBatchCheck { get; private set; }

        private System.ComponentModel.ICollectionView collectionView;

        public TeacherSubmissionsWindow()
        {
            InitializeComponent();
            LoadData();
        }

        private void LoadData()
        {
            settings = SettingsManager.Load();
            data = OrganizationRepository.Load(settings);
            
            if (UserSession.CurrentTeacher == null) return;

            var submissions = OrganizationRepository.GetSubmissionsForTeacher(data, UserSession.CurrentTeacher.Id);
            
            viewModels = submissions.Select(s => new SubmissionViewModel(s, data)).ToList();
            
            collectionView = System.Windows.Data.CollectionViewSource.GetDefaultView(viewModels);
            collectionView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("GroupName"));
            collectionView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("TaskTitle"));
            
            SubmissionsListBox.ItemsSource = collectionView;
        }

        private void SelectAllNew_Click(object sender, RoutedEventArgs e)
        {
            foreach (var vm in viewModels)
            {
                if (!vm.Submission.IsReadByTeacher)
                    vm.IsSelected = true;
            }
        }

        private void BatchCheck_Click(object sender, RoutedEventArgs e)
        {
            BatchSubmissions = viewModels.Where(vm => vm.IsSelected).Select(vm => vm.Submission).ToList();
            if (!BatchSubmissions.Any())
            {
                MessageBox.Show("Ничего не выбрано.");
                return;
            }
            RequestedBatchCheck = true;
            DialogResult = true;
        }

        private List<TaskAttachment> pendingAttachments = new List<TaskAttachment>();

        private void RefreshDetail(SubmissionViewModel selected)
        {
            DetailHeader.Text = selected.StudentName;
            DetailSubHeader.Text = selected.GroupAndTask;
            
            var historyVms = selected.Submission.History.Select(m => new TeacherSubmissionMessageViewModel(m)).ToList();
            HistoryItemsControl.ItemsSource = historyVms;

            pendingAttachments.Clear();
            PendingAttachmentsList.ItemsSource = null;
        }

        private void AttachFile_Click(object sender, RoutedEventArgs e)
        {
            var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
            if (selected == null) return;

            var dialog = new Microsoft.Win32.OpenFileDialog();
            dialog.Title = "Прикрепить файл к ответу";
            if (dialog.ShowDialog() == true)
            {
                string fileName = System.IO.Path.GetFileName(dialog.FileName);
                
                // We'll actually copy it when saving the response
                pendingAttachments.Add(new TaskAttachment { FileName = fileName, RelativePath = dialog.FileName });
                PendingAttachmentsList.ItemsSource = null;
                PendingAttachmentsList.ItemsSource = pendingAttachments;
            }
        }

        private void RemovePendingAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is TaskAttachment att)
            {
                pendingAttachments.Remove(att);
                PendingAttachmentsList.ItemsSource = null;
                PendingAttachmentsList.ItemsSource = pendingAttachments;
            }
        }

        private void SaveResponse_Click(object sender, RoutedEventArgs e)
        {
            var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
            if (selected != null)
            {
                string text = TeacherCommentBox.Text.Trim();
                if (string.IsNullOrEmpty(text) && pendingAttachments.Count == 0)
                {
                    MessageBox.Show("Введите текст сообщения или прикрепите файл.");
                    return;
                }

                // Create attachments folder in student project
                string projectAttachmentsDir = System.IO.Path.Combine(selected.Submission.ProjectPath, "Attachments");
                if (!System.IO.Directory.Exists(projectAttachmentsDir))
                    System.IO.Directory.CreateDirectory(projectAttachmentsDir);

                var finalAttachments = new List<TaskAttachment>();
                foreach (var att in pendingAttachments)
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

                var msg = new SubmissionMessage
                {
                    AuthorId = UserSession.CurrentTeacher.Id,
                    AuthorName = UserSession.CurrentTeacher.FullName,
                    AuthorRole = "Teacher",
                    Text = text,
                    Timestamp = DateTime.Now.ToString("o"),
                    Attachments = finalAttachments
                };

                selected.Submission.History.Add(msg);
                selected.Submission.Status = "Checked";
                selected.Submission.CheckedAt = DateTime.Now.ToString("o");
                selected.Submission.IsReadByStudent = false;

                OrganizationRepository.SaveSubmission(settings, selected.Submission);
                
                TeacherCommentBox.Clear();
                pendingAttachments.Clear();
                PendingAttachmentsList.ItemsSource = null;

                RefreshDetail(selected);
                MessageBox.Show("Ответ сохранён.");
            }
        }

        private void CheckProject_Click(object sender, RoutedEventArgs e)
        {
            var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
            if (selected != null)
            {
                ResultSubmission = selected.Submission;
                RequestedProjectPath = selected.Submission.ProjectPath;
                RequestedProjectOpen = true;
                DialogResult = true;
            }
        }

        private void OpenHistoricalProject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is TeacherSubmissionMessageViewModel mvm)
            {
                var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
                if (selected != null && !string.IsNullOrEmpty(mvm.Message.ProjectPath))
                {
                    ResultSubmission = selected.Submission;
                    RequestedProjectPath = mvm.Message.ProjectPath;
                    RequestedProjectOpen = true;
                    DialogResult = true;
                }
            }
        }

        private void SubmissionsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
            if (selected != null)
            {
                RefreshDetail(selected);

                // Помечаем как прочитанное
                if (!selected.Submission.IsReadByTeacher)
                {
                    selected.Submission.IsReadByTeacher = true;
                    OrganizationRepository.SaveSubmission(settings, selected.Submission);
                    selected.UpdateIsNew();
                }
            }
        }

        private void DownloadAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is TaskAttachment att)
            {
                var selected = SubmissionsListBox.SelectedItem as SubmissionViewModel;
                if (selected == null) return;

                string fullPath = System.IO.Path.Combine(selected.Submission.ProjectPath, att.RelativePath);
                if (System.IO.File.Exists(fullPath))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true }); }
                    catch (Exception ex) { MessageBox.Show("Не удалось открыть файл: " + ex.Message); }
                }
                else
                {
                    MessageBox.Show("Файл не найден по пути: " + fullPath);
                }
            }
        }

        private void ViewReport_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button btn && btn.DataContext is TeacherSubmissionMessageViewModel mvm)
            {
                if (string.IsNullOrEmpty(mvm.Message.ValidationReportPath))
                {
                    MessageBox.Show("Путь к отчёту не задан.");
                    return;
                }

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
                                // Find the Submission this message belongs to.
                                var subForReport = data.Submissions.FirstOrDefault(s => s.History.Any(h => h.Id == mvm.Message.Id));
                                
                                var reportWin = new ReportWindow(report, subForReport?.AssignmentId, subForReport?.ProjectPath);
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
                    
                    // Find the Submission this message belongs to.
                    var submission = data.Submissions.FirstOrDefault(s => s.History.Any(h => h.Id == mvm.Message.Id));
                    
                    var reportWindow = new ValidationResultWindow(content, submission?.AssignmentId, submission?.ProjectPath);
                    reportWindow.Owner = this;
                    reportWindow.ShowDialog();
                }
                else
                {
                    MessageBox.Show("Файл отчёта не найден: " + mvm.Message.ValidationReportPath);
                }
            }
        }
    }

    public class TeacherSubmissionMessageViewModel
    {
        public SubmissionMessage Message { get; }
        public string AuthorName => Message.AuthorName;
        public string Text => Message.Text;
        public string TimestampStr { get; }
        public List<TaskAttachment> Attachments => Message.Attachments;
        public Visibility ReportVisibility => string.IsNullOrEmpty(Message.ValidationReportPath) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility InternalVisibility => Message.IsInternal ? Visibility.Visible : Visibility.Collapsed;
        public string BackgroundBrush => Message.IsInternal ? "#FFF9C4" : (Message.AuthorRole == "Teacher" ? "#E3F2FD" : "#F5F5F5");
        public Visibility OpenProjectVisibility => (!string.IsNullOrEmpty(Message.ProjectPath) && System.IO.Directory.Exists(Message.ProjectPath)) ? Visibility.Visible : Visibility.Collapsed;

        public TeacherSubmissionMessageViewModel(SubmissionMessage m)
        {
            Message = m;
            if (DateTime.TryParse(m.Timestamp, out var dt))
                TimestampStr = dt.ToString("g");
            else
                TimestampStr = m.Timestamp;
        }
    }

    public class SubmissionViewModel : System.ComponentModel.INotifyPropertyChanged
    {
        public Submission Submission { get; }
        public string StudentName { get; }
        public string TaskTitle { get; }
        public string GroupName { get; }
        public string SubmittedAtStr { get; }
        public string GroupAndTask => $"{GroupName} / {TaskTitle}";

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
        }

        public Visibility IsNewVisibility => (!Submission.IsReadByTeacher) ? Visibility.Visible : Visibility.Collapsed;

        public SubmissionViewModel(Submission s, OrganizationData data)
        {
            Submission = s;
            StudentName = OrganizationRepository.GetStudentName(data, s.StudentId);
            
            var assignment = data.Assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
            TaskTitle = assignment?.TaskTitle ?? "—";
            GroupName = assignment != null ? OrganizationRepository.GetGroupName(data, assignment.GroupId) : "—";

            if (DateTime.TryParse(s.SubmittedAt, out var dt))
                SubmittedAtStr = dt.ToString("g");
            else
                SubmittedAtStr = s.SubmittedAt;
        }

        public void UpdateIsNew()
        {
            OnPropertyChanged(nameof(IsNewVisibility));
        }

        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}
