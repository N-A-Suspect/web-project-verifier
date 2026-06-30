using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class TaskSelectionWindow : Window
    {
        public TaskModel SelectedTask { get; private set; }
        private string coursesRoot;
        private AppSettings settings;
        private OrganizationData organizationData;
        private Teacher _currentTeacher;
        private Student _currentStudent;
        private HashSet<string> _studentAssignedTasks;
        private bool _suppressTeacherToggleEvent;
        private FileSystemItem _dragItem;
        private Point _dragStartPoint;
        private bool _isDragging;

        public TaskSelectionWindow()
        {
            InitializeComponent();
            App.StartAiSidecar();
            settings = SettingsManager.Load();
            coursesRoot = settings.CoursesRootPath;
            organizationData = OrganizationRepository.Load(settings);
            bool modified = CourseTaskHelper.MigrateLegacyCourses(coursesRoot, organizationData);
            modified |= CourseTaskHelper.RelocateOrphanedTasks(coursesRoot, organizationData);
            if (modified) OrganizationRepository.Save(settings, organizationData);

            OrganizationRepository.StartWatching(settings);
            OrganizationRepository.DataChanged += OnOrganizationDataChanged;

            if (!Directory.Exists(coursesRoot)) Directory.CreateDirectory(coursesRoot);

            Closed += (_, __) =>
            {
                OrganizationRepository.DataChanged -= OnOrganizationDataChanged;
            };

            ApplySessionRole();
            RefreshTreeView();
        }

        private void ApplySessionRole()
        {
            if (UserSession.IsStudent)
            {
                _currentStudent = UserSession.CurrentStudent;
                _studentAssignedTasks = OrganizationRepository.GetAssignedTaskPathsForStudent(
                    organizationData, _currentStudent.Id);

                if (_studentAssignedTasks.Count == 0)
                    MessageBox.Show("Для вас пока нет назначенных заданий.", "Нет назначений",
                        MessageBoxButton.OK, MessageBoxImage.Information);
            }

            if (UserSession.IsTeacher)
            {
                _currentTeacher = UserSession.CurrentTeacher;
                TeacherModeLabel.Visibility = Visibility.Visible;
                TeacherModeToggle.Visibility = Visibility.Visible;
                _suppressTeacherToggleEvent = true;
                TeacherModeToggle.IsChecked = true;
                _suppressTeacherToggleEvent = false;
                EnableTeacherModeUi();
            }
            else if (UserSession.IsAdministrator)
            {
                OrganizationBtn.Visibility = Visibility.Visible;
                TeacherModeLabel.Visibility = Visibility.Visible;
                TeacherModeToggle.Visibility = Visibility.Visible;
            }
        }

        private void OnOrganizationDataChanged()
        {
            Dispatcher.Invoke(() =>
            {
                organizationData = OrganizationRepository.Load(settings);
                bool modified = CourseTaskHelper.MigrateLegacyCourses(coursesRoot, organizationData);
                modified |= CourseTaskHelper.RelocateOrphanedTasks(coursesRoot, organizationData);
                if (modified) OrganizationRepository.Save(settings, organizationData);
                if (_currentStudent != null)
                {
                    _studentAssignedTasks = OrganizationRepository.GetAssignedTaskPathsForStudent(
                        organizationData, _currentStudent.Id);
                }
                RefreshTreeView();
            });
        }

        private void RefreshTreeView()
        {
            var rootItems = BuildRootItems();
            if (_currentStudent != null && _studentAssignedTasks != null)
                rootItems = FilterItemsByAssignments(rootItems);

            CoursesTreeView.ItemsSource = rootItems;
        }

        private List<FileSystemItem> BuildRootItems()
        {
            var items = new List<FileSystemItem>();

            string unassignedRoot = CourseTaskHelper.GetUnassignedRoot(coursesRoot);
            if (Directory.Exists(unassignedRoot) && !UserSession.IsStudent)
            {
                var unassigned = ScanDirectory(unassignedRoot, null);
                if (unassigned.Count > 0)
                {
                    items.Add(new FileSystemItem
                    {
                        Name = "📦 Задания без привязки",
                        FullPath = unassignedRoot,
                        Children = unassigned
                    });
                }
            }

            if (UserSession.IsTeacher && _currentTeacher != null)
            {
                string teacherRoot = CourseTaskHelper.GetTeacherRoot(coursesRoot, _currentTeacher.Id);
                items.AddRange(ScanDirectory(teacherRoot, _currentTeacher.Id));
            }
            else if (UserSession.IsAdministrator)
            {
                string teachersContainer = CourseTaskHelper.GetTeachersContainer(coursesRoot);
                if (Directory.Exists(teachersContainer))
                {
                    foreach (string teacherDir in Directory.GetDirectories(teachersContainer))
                    {
                        string teacherId = Path.GetFileName(teacherDir);
                        if (CourseTaskHelper.IsSystemFolder(teacherId)) continue;

                        var teacher = organizationData.Teachers.FirstOrDefault(t => t.Id == teacherId);
                        items.Add(new FileSystemItem
                        {
                            Name = "👤 " + (teacher?.FullName ?? teacherId),
                            FullPath = teacherDir,
                            IsTeacherNode = true,
                            TeacherId = teacherId,
                            Children = ScanDirectory(teacherDir, teacherId)
                        });
                    }
                }
            }
            else
            {
                // Scan ROOT directory for any legacy/unassigned tasks
                items.AddRange(ScanDirectory(coursesRoot, null));

                string teachersContainer = CourseTaskHelper.GetTeachersContainer(coursesRoot);
                if (Directory.Exists(teachersContainer))
                {
                    foreach (string teacherDir in Directory.GetDirectories(teachersContainer))
                    {
                        string teacherId = Path.GetFileName(teacherDir);
                        if (CourseTaskHelper.IsSystemFolder(teacherId)) continue;
                        items.AddRange(ScanDirectory(teacherDir, teacherId));
                    }
                }
            }

            return items.OrderBy(i => i.Name).ToList();
        }

        private List<FileSystemItem> FilterItemsByAssignments(List<FileSystemItem> items)
        {
            var filtered = new List<FileSystemItem>();
            foreach (var item in items)
            {
                if (item.IsTask)
                {
                    string rel = OrganizationRepository.NormalizeTaskPath(item.TaskData?.DirectoryName ?? Path.GetRelativePath(coursesRoot, item.FullPath));
                    if (_studentAssignedTasks.Contains(rel))
                        filtered.Add(item);
                }
                else
                {
                    var children = FilterItemsByAssignments(item.Children ?? new List<FileSystemItem>());
                    if (children.Count > 0)
                    {
                        item.Children = children;
                        filtered.Add(item);
                    }
                }
            }
            return filtered;
        }

        private List<FileSystemItem> ScanDirectory(string path, string ownerTeacherId)
        {
            var items = new List<FileSystemItem>();
            if (!Directory.Exists(path)) return items;

            foreach (var dir in Directory.GetDirectories(path))
            {
                var dirInfo = new DirectoryInfo(dir);
                string folderName = dirInfo.Name;
                if (folderName.StartsWith(".")) continue;
                if (folderName == CourseTaskHelper.TeachersContainerName) continue;
                if (CourseTaskHelper.IsDeletedFolder(folderName)) continue;

                string itemTeacherId = ownerTeacherId;
                if (string.IsNullOrEmpty(itemTeacherId))
                    itemTeacherId = CourseTaskHelper.GetTeacherIdFromPath(coursesRoot, dir);

                var item = new FileSystemItem
                {
                    FullPath = dir,
                    IsTask = false,
                    TeacherId = itemTeacherId ?? ""
                };

                string taskConfigPath = Path.Combine(dir, "task.json");
                if (File.Exists(taskConfigPath))
                {
                    try
                    {
                        item.TaskData = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(taskConfigPath));
                        if (item.TaskData == null) continue;

                        item.TaskData.DirectoryName = Path.GetRelativePath(coursesRoot, dir);
                        if (!ShouldShowTask(item.TaskData))
                            continue;

                        item.IsTask = true;
                        item.Name = "📝 " + item.TaskData.Title;
                    }
                    catch { continue; }
                }
                else
                {
                    var courseMeta = CourseTaskHelper.LoadCourse(dir);
                    var topicMeta = CourseTaskHelper.LoadTopic(dir);
                    bool isDirectCourse = courseMeta != null
                        || (!string.IsNullOrEmpty(ownerTeacherId)
                            && string.Equals(Path.GetDirectoryName(dir), CourseTaskHelper.GetTeacherRoot(coursesRoot, ownerTeacherId), StringComparison.OrdinalIgnoreCase));

                    if (courseMeta != null)
                    {
                        item.IsCourse = true;
                        item.TeacherId = courseMeta.TeacherId;
                        item.Name = "📚 " + (string.IsNullOrWhiteSpace(courseMeta.Title) ? dirInfo.Name : courseMeta.Title);
                    }
                    else if (topicMeta != null)
                    {
                        item.IsTopic = true;
                        item.TeacherId = topicMeta.TeacherId;
                        item.Name = "📂 " + (string.IsNullOrWhiteSpace(topicMeta.Title) ? dirInfo.Name : topicMeta.Title);
                    }
                    else if (isDirectCourse)
                    {
                        item.IsCourse = true;
                        item.Name = "📚 " + dirInfo.Name;
                    }
                    else
                    {
                        item.Name = "📁 " + dirInfo.Name;
                    }

                    item.Children = ScanDirectory(dir, itemTeacherId);
                    if (item.Children.Count == 0 && UserSession.IsStudent && !item.IsCourse && !item.IsTopic)
                        continue;
                }

                items.Add(item);
            }

            return items.OrderBy(i => i.IsTask).ThenBy(i => i.Name).ToList();
        }

        private bool ShouldShowTask(TaskModel task)
        {
            if (task == null) return false;

            if (UserSession.IsTeacher && _currentTeacher != null)
                return CourseTaskHelper.BelongsToTeacher(task, _currentTeacher.Id);

            return true;
        }

        private void CoursesTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (CoursesTreeView.SelectedItem is FileSystemItem item && item.IsTask)
            {
                EmptyStatePanel.Visibility = Visibility.Collapsed;
                TaskDetailsPanel.Visibility = Visibility.Visible;

                DetailTitle.Text = item.TaskData.Title;
                DetailDescription.Text = string.IsNullOrWhiteSpace(item.TaskData.Description) ? "Описание отсутствует." : item.TaskData.Description;
                DetailComplexity.Text = string.IsNullOrWhiteSpace(item.TaskData.Complexity) ? "Не указана" : item.TaskData.Complexity;
                DetailTime.Text = string.IsNullOrWhiteSpace(item.TaskData.TimeLimit) ? "Не указано" : item.TaskData.TimeLimit;
                DetailJsTests.Text = string.IsNullOrWhiteSpace(item.TaskData.JsTests) ? "// Нет тестов" : item.TaskData.JsTests;
                DetailPhpTests.Text = string.IsNullOrWhiteSpace(item.TaskData.PhpTests) ? "// Нет тестов" : item.TaskData.PhpTests;

                // Загрузка настроек проверки
                DomEnabledCheck.IsChecked = item.TaskData.DomCheckEnabled;
                DomStrictCheck.IsChecked = item.TaskData.DomCheckStrict;
                CssEnabledCheck.IsChecked = item.TaskData.CssCheckEnabled;
                CssVisualCheck.IsChecked = item.TaskData.CssCheckVisual;
                JsEnabledCheck.IsChecked = item.TaskData.JsCheckEnabled;
                JsAutoCompareCheck.IsChecked = item.TaskData.JsAutoCompareEnabled;
                PhpEnabledCheck.IsChecked = item.TaskData.PhpCheckEnabled;
                PhpAutoCompareCheck.IsChecked = item.TaskData.PhpAutoCompareEnabled;
                PhpSyntaxCheck.IsChecked = item.TaskData.PhpCheckSyntax;

                SetVerificationCheckboxesEnabled(false);

                SelectedTask = item.TaskData;

                AttachmentsList.ItemsSource = null;
                AttachmentsList.ItemsSource = SelectedTask.Attachments;
            }
            else
            {
                EmptyStatePanel.Visibility = Visibility.Visible;
                TaskDetailsPanel.Visibility = Visibility.Hidden;
                SelectedTask = null;
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            bool allowed = UserSession.IsAdministrator;

            if (!allowed)
            {
                var dialog = new InputDialog("Введите пароль для доступа к настройкам:", "Доступ ограничен", "");
                dialog.Owner = this;
                if (dialog.ShowDialog() == true)
                {
                    allowed = dialog.InputText == settings.TeacherPassword
                              || OrganizationRepository.VerifyAdminPassword(organizationData, dialog.InputText);
                }
            }

            if (!allowed)
            {
                MessageBox.Show("Неверный пароль.");
                return;
            }

            var settingsWin = new SettingsWindow();
            settingsWin.Owner = this;
            if (settingsWin.ShowDialog() == true)
            {
                settings = SettingsManager.Load();
                coursesRoot = settings.CoursesRootPath;
                organizationData = OrganizationRepository.Load(settings);
                CourseTaskHelper.RelocateOrphanedTasks(coursesRoot, organizationData);
                RefreshTreeView();
            }
        }

        private void Organization_Click(object sender, RoutedEventArgs e)
        {
            if (!UserSession.IsAdministrator)
                return;

            organizationData = OrganizationRepository.Load(settings);
            var win = new OrganizationWindow(settings, isAdmin: true);
            win.Owner = this;
            win.ShowDialog();
            organizationData = OrganizationRepository.Load(settings);
            CourseTaskHelper.RelocateOrphanedTasks(coursesRoot, organizationData);
            RefreshTreeView();
        }

        private void AssignTask_Click(object sender, RoutedEventArgs e)
        {
            if (!UserSession.IsTeacher || _currentTeacher == null)
            {
                MessageBox.Show("Назначать задания могут только преподаватели.");
                return;
            }

            organizationData = OrganizationRepository.Load(settings);

            string preselectedPath = null;
            if (CoursesTreeView.SelectedItem is FileSystemItem { IsTask: true } selected && selected.TaskData != null)
                preselectedPath = selected.TaskData.DirectoryName;

            var dialog = new AssignmentDialog(settings, organizationData, _currentTeacher.Id, null, preselectedPath);
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                organizationData.Assignments.Add(dialog.Result);
                OrganizationRepository.Save(settings, organizationData);
                MessageBox.Show("Задание назначено.");
            }
        }

        private Teacher ResolveTeacherForEdit()
        {
            if (UserSession.IsTeacher && UserSession.CurrentTeacher != null)
                return UserSession.CurrentTeacher;

            if (UserSession.IsAdministrator)
            {
                if (CoursesTreeView.SelectedItem is FileSystemItem selected && !string.IsNullOrEmpty(selected.TeacherId))
                {
                    return organizationData.Teachers.FirstOrDefault(t => t.Id == selected.TeacherId)
                           ?? UserSession.CurrentTeacher;
                }

                var teachers = organizationData.Teachers.Where(t => t.IsActive).ToList();
                if (teachers.Count == 0)
                {
                    MessageBox.Show("Сначала добавьте преподавателя в организации.");
                    return null;
                }

                var picker = new TeacherPickerDialog(teachers);
                picker.Owner = this;
                return picker.ShowDialog() == true ? picker.SelectedTeacher : null;
            }

            return null;
        }

        private string GetTeacherCoursesRoot(Teacher teacher)
        {
            return CourseTaskHelper.GetTeacherRoot(coursesRoot, teacher.Id);
        }

        private string ResolveContentParentPath(bool forTopic)
        {
            if (CoursesTreeView.SelectedItem is FileSystemItem selected)
            {
                if (selected.IsTask)
                    return Path.GetDirectoryName(selected.FullPath);

                if (selected.IsTeacherNode)
                    return selected.FullPath;

                return selected.FullPath;
            }

            Teacher teacher = ResolveTeacherForEdit();
            return teacher == null ? null : GetTeacherCoursesRoot(teacher);
        }

        private void CreateCourse_Click(object sender, RoutedEventArgs e)
        {
            Teacher teacher = ResolveTeacherForEdit();
            if (teacher == null) return;

            var dialog = new InputDialog("Введите название курса:", "Новый курс", "Курс 1");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true) return;

            string courseName = dialog.InputText?.Trim();
            if (string.IsNullOrWhiteSpace(courseName)) return;

            string teacherRoot = GetTeacherCoursesRoot(teacher);
            string newCoursePath = Path.Combine(teacherRoot, courseName);
            if (Directory.Exists(newCoursePath))
            {
                MessageBox.Show("У вас уже есть курс с таким названием.");
                return;
            }

            Directory.CreateDirectory(newCoursePath);
            CourseTaskHelper.SaveCourse(newCoursePath, new CourseModel
            {
                Title = courseName,
                TeacherId = teacher.Id,
                TeacherName = teacher.FullName
            });
            RefreshTreeView();
        }

        private void CreateTopic_Click(object sender, RoutedEventArgs e)
        {
            Teacher teacher = ResolveTeacherForEdit();
            if (teacher == null) return;

            string parentPath = ResolveContentParentPath(forTopic: true);
            if (string.IsNullOrEmpty(parentPath) || !CourseTaskHelper.IsValidContentParent(coursesRoot, parentPath))
            {
                parentPath = GetTeacherCoursesRoot(teacher);
            }

            var dialog = new InputDialog("Введите название темы:", "Новая тема", "Тема 1");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true) return;

            string topicName = dialog.InputText?.Trim();
            if (string.IsNullOrWhiteSpace(topicName)) return;

            string newTopicPath = Path.Combine(parentPath, topicName);
            if (Directory.Exists(newTopicPath))
            {
                MessageBox.Show("Тема с таким именем уже существует в этой папке.");
                return;
            }

            Directory.CreateDirectory(newTopicPath);
            CourseTaskHelper.SaveTopic(newTopicPath, new TopicModel
            {
                Title = topicName,
                TeacherId = teacher.Id,
                TeacherName = teacher.FullName
            });
            RefreshTreeView();
        }

        private void CreateTask_Click(object sender, RoutedEventArgs e)
        {
            Teacher teacher = ResolveTeacherForEdit();
            if (teacher == null) return;

            string parentPath = ResolveContentParentPath(forTopic: false) ?? GetTeacherCoursesRoot(teacher);

            var dialog = new InputDialog("Введите название задачи:", "Новая задача", "Задача 1");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true) return;

            string taskName = dialog.InputText?.Trim();
            if (string.IsNullOrWhiteSpace(taskName)) return;

            string safeFolderName = string.Concat(taskName.Split(Path.GetInvalidFileNameChars()));
            string taskPath = Path.Combine(parentPath, safeFolderName);

            if (Directory.Exists(taskPath))
            {
                MessageBox.Show("Задача с таким именем уже существует в этой папке.");
                return;
            }

            Directory.CreateDirectory(taskPath);
            var meta = new TaskModel
            {
                Title = taskName,
                Description = "Описание новой задачи",
                TeacherId = teacher.Id,
                TeacherName = teacher.FullName
            };
            File.WriteAllText(Path.Combine(taskPath, "task.json"), JsonSerializer.Serialize(meta));
            RefreshTreeView();
        }

        private bool ConfirmDeletePermission(Teacher ownerTeacher)
        {
            organizationData = OrganizationRepository.Load(settings);

            if (UserSession.IsAdministrator)
            {
                var dlg = new PasswordConfirmDialog("Введите пароль администратора для удаления:", "Подтверждение удаления");
                dlg.Owner = this;
                if (dlg.ShowDialog() != true) return false;
                return OrganizationRepository.VerifyAdminPassword(organizationData, dlg.Password);
            }

            if (ownerTeacher == null)
                ownerTeacher = UserSession.CurrentTeacher ?? ResolveTeacherForEdit();

            if (ownerTeacher == null)
            {
                MessageBox.Show("Не удалось определить преподавателя.");
                return false;
            }

            var pwdDlg = new PasswordConfirmDialog(
                $"Введите пароль преподавателя ({ownerTeacher.FullName}) для удаления:",
                "Подтверждение удаления");
            pwdDlg.Owner = this;
            if (pwdDlg.ShowDialog() != true) return false;

            if (OrganizationRepository.AuthenticateTeacher(organizationData, ownerTeacher.Login, pwdDlg.Password) == null)
            {
                MessageBox.Show("Неверный пароль.");
                return false;
            }

            return true;
        }

        private Teacher GetItemOwnerTeacher(FileSystemItem item)
        {
            if (!string.IsNullOrEmpty(item.TeacherId))
                return organizationData.Teachers.FirstOrDefault(t => t.Id == item.TeacherId);

            string teacherId = CourseTaskHelper.GetTeacherIdFromPath(coursesRoot, item.FullPath);
            return organizationData.Teachers.FirstOrDefault(t => t.Id == teacherId);
        }

        private void DeleteSelectedItem_Click(object sender, RoutedEventArgs e)
        {
            if (CoursesTreeView.SelectedItem is not FileSystemItem item)
                return;

            if (item.IsTeacherNode)
            {
                MessageBox.Show("Нельзя удалить узел преподавателя.");
                return;
            }

            if (MessageBox.Show(
                    $"Пометить «{item.Name}» как удалённое?\nПапка будет переименована (…_DELETED). Восстановление — в организации (админ).",
                    "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            Teacher owner = GetItemOwnerTeacher(item);
            if (!ConfirmDeletePermission(owner))
                return;

            try
            {
                organizationData = OrganizationRepository.Load(settings);
                CourseTaskHelper.SoftDeleteItem(coursesRoot, item.FullPath, organizationData);
                OrganizationRepository.Save(settings, organizationData);
                RefreshTreeView();
                MessageBox.Show("Элемент перемещён в удалённые (переименован). Администратор может восстановить его в разделе «Корзина».");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при удалении: {ex.Message}");
            }
        }

        private void TeacherModeToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressTeacherToggleEvent) return;
            EnableTeacherModeUi();
        }

        private void TeacherModeToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressTeacherToggleEvent) return;

            if (TeacherSidebarActions != null) TeacherSidebarActions.Visibility = Visibility.Collapsed;
            if (TeacherSettingsPanel != null) TeacherSettingsPanel.Visibility = Visibility.Collapsed;
            if (StartTaskBtn != null) StartTaskBtn.Content = "Начать выполнение 🚀";

            if (_isEditing) EditDescription_Click(null, null);
        }

        private void EnableTeacherModeUi()
        {
            if (TeacherSidebarActions != null) TeacherSidebarActions.Visibility = Visibility.Visible;
            if (TeacherSettingsPanel != null) TeacherSettingsPanel.Visibility = Visibility.Visible;
            if (StartTaskBtn != null) StartTaskBtn.Content = "Проверить задачу 🔍";
        }

        private void SelectTask_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask != null)
            {
                this.DialogResult = true;
            }
        }

        private bool _isEditing = false;

        private void UploadAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask != null)
            {
                var dialog = new Microsoft.Win32.OpenFileDialog();
                dialog.Title = "Выберите файл для прикрепления";
                if (dialog.ShowDialog() == true)
                {
                    try
                    {
                        string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                        string attachDir = Path.Combine(taskDir, "attachments");
                        if (!Directory.Exists(attachDir)) Directory.CreateDirectory(attachDir);

                        string fileName = Path.GetFileName(dialog.FileName);
                        string destPath = Path.Combine(attachDir, fileName);

                        File.Copy(dialog.FileName, destPath, true);

                        if (SelectedTask.Attachments == null) SelectedTask.Attachments = new List<TaskAttachment>();

                        if (!SelectedTask.Attachments.Any(a => a.FileName == fileName))
                        {
                            SelectedTask.Attachments.Add(new TaskAttachment
                            {
                                FileName = fileName,
                                RelativePath = Path.Combine("attachments", fileName)
                            });
                        }

                        SaveTaskMetadata();
                        AttachmentsList.ItemsSource = null;
                        AttachmentsList.ItemsSource = SelectedTask.Attachments;

                        MessageBox.Show("Файл успешно прикреплен!");
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Ошибка при загрузке файла: {ex.Message}");
                    }
                }
            }
        }

        private void Attachment_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is TaskAttachment attachment && SelectedTask != null)
            {
                try
                {
                    string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                    string fullPath = Path.Combine(taskDir, attachment.RelativePath);

                    if (File.Exists(fullPath))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true });
                    }
                    else
                    {
                        MessageBox.Show("Файл не найден.");
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка при открытии файла: {ex.Message}");
                }
            }
        }

        private void DeleteAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is TaskAttachment attachment && SelectedTask != null)
            {
                if (MessageBox.Show($"Удалить прикрепленный файл '{attachment.FileName}'?", "Удаление", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    try
                    {
                        string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                        string fullPath = Path.Combine(taskDir, attachment.RelativePath);

                        if (File.Exists(fullPath)) File.Delete(fullPath);

                        SelectedTask.Attachments.Remove(attachment);
                        SaveTaskMetadata();

                        AttachmentsList.ItemsSource = null;
                        AttachmentsList.ItemsSource = SelectedTask.Attachments;
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Ошибка при удалении: {ex.Message}");
                    }
                }
            }
        }

        private void SaveTaskMetadata()
        {
            if (SelectedTask == null) return;
            try
            {
                string destDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                string configPath = Path.Combine(destDir, "task.json");
                File.WriteAllText(configPath, JsonSerializer.Serialize(SelectedTask));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка сохранения метаданных: {ex.Message}");
            }
        }

        private void EditDescription_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask != null)
            {
                var btn = sender as Button;
                if (!_isEditing)
                {
                    _isEditing = true;
                    btn.Content = "💾 Сохранить";
                    btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E8F5E9"));

                    DetailTitle.Visibility = Visibility.Collapsed;
                    DetailTitleEdit.Visibility = Visibility.Visible;
                    DetailTitleEdit.Text = SelectedTask.Title;

                    DetailDescription.Visibility = Visibility.Collapsed;
                    DetailDescriptionEdit.Visibility = Visibility.Visible;
                    DetailDescriptionEdit.Text = SelectedTask.Description;

                    DetailComplexity.Visibility = Visibility.Collapsed;
                    DetailComplexityEdit.Visibility = Visibility.Visible;
                    DetailComplexityEdit.Text = SelectedTask.Complexity;

                    DetailTime.Visibility = Visibility.Collapsed;
                    DetailTimeEdit.Visibility = Visibility.Visible;
                    DetailTimeEdit.Text = SelectedTask.TimeLimit;

                    DetailJsTests.Visibility = Visibility.Collapsed;
                    DetailJsTestsEdit.Visibility = Visibility.Visible;
                    DetailJsTestsEdit.Text = SelectedTask.JsTests;

                    DetailPhpTests.Visibility = Visibility.Collapsed;
                    DetailPhpTestsEdit.Visibility = Visibility.Visible;
                    DetailPhpTestsEdit.Text = SelectedTask.PhpTests;

                    SetVerificationCheckboxesEnabled(true);
                }
                else
                {
                    _isEditing = false;
                    btn.Content = "✏️ Описание";
                    btn.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));

                    SelectedTask.Title = DetailTitleEdit.Text;
                    SelectedTask.Description = DetailDescriptionEdit.Text;
                    SelectedTask.Complexity = DetailComplexityEdit.Text;
                    SelectedTask.TimeLimit = DetailTimeEdit.Text;
                    SelectedTask.JsTests = DetailJsTestsEdit.Text;
                    SelectedTask.PhpTests = DetailPhpTestsEdit.Text;

                    // Сохранение настроек проверки
                    SelectedTask.DomCheckEnabled = DomEnabledCheck.IsChecked ?? false;
                    SelectedTask.DomCheckStrict = DomStrictCheck.IsChecked ?? false;
                    SelectedTask.CssCheckEnabled = CssEnabledCheck.IsChecked ?? false;
                    SelectedTask.CssCheckVisual = CssVisualCheck.IsChecked ?? false;
                    SelectedTask.JsCheckEnabled = JsEnabledCheck.IsChecked ?? false;
                    SelectedTask.JsAutoCompareEnabled = JsAutoCompareCheck.IsChecked ?? false;
                    SelectedTask.PhpCheckEnabled = PhpEnabledCheck.IsChecked ?? false;
                    SelectedTask.PhpAutoCompareEnabled = PhpAutoCompareCheck.IsChecked ?? false;
                    SelectedTask.PhpCheckSyntax = PhpSyntaxCheck.IsChecked ?? false;

                    SetVerificationCheckboxesEnabled(false);

                    DetailTitle.Text = SelectedTask.Title;
                    DetailDescription.Text = SelectedTask.Description;
                    DetailComplexity.Text = SelectedTask.Complexity;
                    DetailTime.Text = SelectedTask.TimeLimit;
                    DetailJsTests.Text = string.IsNullOrWhiteSpace(SelectedTask.JsTests) ? "// Нет тестов" : SelectedTask.JsTests;
                    DetailPhpTests.Text = string.IsNullOrWhiteSpace(SelectedTask.PhpTests) ? "// Нет тестов" : SelectedTask.PhpTests;

                    DetailTitle.Visibility = Visibility.Visible;
                    DetailTitleEdit.Visibility = Visibility.Collapsed;

                    DetailDescription.Visibility = Visibility.Visible;
                    DetailDescriptionEdit.Visibility = Visibility.Collapsed;

                    DetailComplexity.Visibility = Visibility.Visible;
                    DetailComplexityEdit.Visibility = Visibility.Collapsed;

                    DetailTime.Visibility = Visibility.Visible;
                    DetailTimeEdit.Visibility = Visibility.Collapsed;

                    DetailJsTests.Visibility = Visibility.Visible;
                    DetailJsTestsEdit.Visibility = Visibility.Collapsed;

                    DetailPhpTests.Visibility = Visibility.Visible;
                    DetailPhpTestsEdit.Visibility = Visibility.Collapsed;

                    SaveTaskMetadata();
                    RefreshTreeView();
                }
            }
        }

        private async void AiGenerateTests_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask == null) return;

            var btn = sender as Button;
            var originalContent = btn.Content;
            btn.Content = "⏳ Думаю...";
            btn.IsEnabled = false;

            try
            {
                var client = new HttpClient();
                client.Timeout = TimeSpan.FromMinutes(5);

                string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                string refDir = Path.Combine(taskDir, ".reference");
                var referenceFiles = new Dictionary<string, string>();

                if (Directory.Exists(refDir))
                {
                    string extension = btn.Name == "AiJsBtn" ? "*.js" : "*.php";
                    foreach (var file in Directory.GetFiles(refDir, extension, SearchOption.AllDirectories))
                    {
                        try
                        {
                            string relPath = Path.GetRelativePath(refDir, file);
                            string contentText = File.ReadAllText(file);
                            referenceFiles[relPath] = contentText;
                        }
                        catch { }
                    }
                }

                // Второе требование пользователя: комментарий к промту
                bool hasReference = referenceFiles.Count > 0;
                string promptTitle = hasReference ? "Комментарий к проверке (необязательно)" : "Комментарий к проверке (ОБЯЗАТЕЛЬНО, нет эталона)";
                var commentDialog = new InputDialog("Введите ваши пожелания к проверкам (например, 'Проверь наличие анимации' или 'Проверь подключение к БД'):", promptTitle, "");
                commentDialog.Owner = this;
                
                string teacherComment = "";
                if (commentDialog.ShowDialog() == true)
                {
                    teacherComment = commentDialog.InputText ?? "";
                }

                if (!hasReference && string.IsNullOrWhiteSpace(teacherComment))
                {
                    MessageBox.Show("Поскольку эталонное решение отсутствует, вы ДОЛЖНЫ написать комментарий, что именно должен проверять ИИ.", "Требуется комментарий", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var requestData = new
                {
                    title = DetailTitleEdit.Text,
                    description = DetailDescriptionEdit.Text,
                    complexity = DetailComplexityEdit.Text,
                    type = btn.Name == "AiJsBtn" ? "js" : "php",
                    referenceFiles = referenceFiles,
                    teacherComment = teacherComment
                };
                var content = new StringContent(JsonSerializer.Serialize(requestData), Encoding.UTF8, "application/json");

                // Попытка отправить запрос с несколькими повторами в случае, если сервер еще запускается
                HttpResponseMessage response = null;
                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        response = await client.PostAsync("http://127.0.0.1:3001/api/generate-checks", content);
                        break;
                    }
                    catch (HttpRequestException ex) when (i < 2)
                    {
                        // Если сервер еще не готов, ждем немного
                        await Task.Delay(2000);
                    }
                }

                if (response != null && response.IsSuccessStatusCode)
                {
                    var resultRaw = await response.Content.ReadAsStringAsync();
                    var result = JsonSerializer.Deserialize<JsonElement>(resultRaw);

                    if (btn.Name == "AiJsBtn")
                        DetailJsTestsEdit.Text = result.GetProperty("js").GetString();
                    else if (btn.Name == "AiPhpBtn")
                        DetailPhpTestsEdit.Text = result.GetProperty("php").GetString();
                }
                else if (response != null)
                {
                    MessageBox.Show("Ошибка AI: " + await response.Content.ReadAsStringAsync());
                }
                else
                {
                    MessageBox.Show("Не удалось связаться с AI-помощником. Убедитесь, что сервер запущен (127.0.0.1:3001).");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось связаться с AI-помощником. Убедитесь, что сервер запущен.\n" + ex.Message);
            }
            finally
            {
                btn.Content = originalContent;
                btn.IsEnabled = true;
            }
        }

        private void SetVerificationCheckboxesEnabled(bool enabled)
        {
            DomEnabledCheck.IsEnabled = enabled;
            DomStrictCheck.IsEnabled = enabled;
            CssEnabledCheck.IsEnabled = enabled;
            CssVisualCheck.IsEnabled = enabled;
            JsEnabledCheck.IsEnabled = enabled;
            JsAutoCompareCheck.IsEnabled = enabled;
            PhpEnabledCheck.IsEnabled = enabled;
            PhpAutoCompareCheck.IsEnabled = enabled;
            PhpSyntaxCheck.IsEnabled = enabled;
        }

        private void UploadTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask != null)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog();
                dialog.Title = "Выберите папку с шаблоном задачи (исходные файлы)";
                if (dialog.ShowDialog() == true)
                {
                    string sourceDir = dialog.FolderName;
                    string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);

                    try
                    {
                        // Очищаем старые файлы шаблона (все .enc кроме .reference)
                        foreach (var file in Directory.GetFiles(taskDir, "*.enc", SearchOption.AllDirectories))
                        {
                            if (!file.Contains(".reference")) File.Delete(file);
                        }

                        // Шифруем новые файлы
                        foreach (var file in Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories))
                        {
                            string relativePath = Path.GetRelativePath(sourceDir, file);
                            string targetFile = Path.Combine(taskDir, relativePath + ".enc");
                            Directory.CreateDirectory(Path.GetDirectoryName(targetFile));

                            byte[] data = File.ReadAllBytes(file);
                            byte[] encrypted = TaskProtector.Encrypt(data);
                            File.WriteAllBytes(targetFile, encrypted);
                        }
                        MessageBox.Show("Шаблон успешно обновлен!");
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Ошибка при загрузке шаблона: {ex.Message}");
                    }
                }
            }
        }

        private void UploadReference_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedTask != null)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog();
                dialog.Title = "Выберите папку с эталонным решением";
                if (dialog.ShowDialog() == true)
                {
                    string sourceDir = dialog.FolderName;
                    string taskDir = Path.Combine(coursesRoot, SelectedTask.DirectoryName);
                    string refDir = Path.Combine(taskDir, ".reference");

                    try
                    {
                        if (Directory.Exists(refDir)) IOUtils.DeleteDirectoryRobust(refDir);
                        Directory.CreateDirectory(refDir);

                        foreach (var file in Directory.GetFiles(sourceDir, "*.*", SearchOption.AllDirectories))
                        {
                            string relativePath = Path.GetRelativePath(sourceDir, file);
                            string targetFile = Path.Combine(refDir, relativePath + ".enc");
                            Directory.CreateDirectory(Path.GetDirectoryName(targetFile));

                            byte[] data = File.ReadAllBytes(file);
                            byte[] encrypted = TaskProtector.Encrypt(data);
                            File.WriteAllBytes(targetFile, encrypted);
                        }
                        MessageBox.Show("Эталонное решение успешно загружено!");
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Ошибка при загрузке эталона: {ex.Message}");
                    }
                }
            }
        }

        private void CoursesTreeView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(null);
            _dragItem = null;

            if (e.OriginalSource is DependencyObject source)
            {
                var treeItem = GetTreeViewItemFromSource(source);
                if (treeItem?.DataContext is FileSystemItem fs && !fs.IsTeacherNode)
                    _dragItem = fs;
            }
        }

        private void CoursesTreeView_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _isDragging)
                return;

            Point position = e.GetPosition(null);
            if (Math.Abs(position.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(position.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _isDragging = true;
            try
            {
                DragDrop.DoDragDrop(CoursesTreeView, _dragItem, DragDropEffects.Move);
            }
            finally
            {
                _isDragging = false;
                _dragItem = null;
            }
        }

        private void CoursesTreeView_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = DragDropEffects.None;
            if (e.Data.GetData(typeof(FileSystemItem)) is not FileSystemItem dragged)
            {
                e.Handled = true;
                return;
            }

            var target = GetDropTargetItem(e);
            if (CanDropItem(dragged, target))
                e.Effects = DragDropEffects.Move;

            e.Handled = true;
        }

        private void CoursesTreeView_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(typeof(FileSystemItem)) is not FileSystemItem dragged)
                return;

            var target = GetDropTargetItem(e);
            if (!CanDropItem(dragged, target))
                return;

            try
            {
                string destDirectory = target != null
                    ? GetDropTargetDirectory(target)
                    : ResolveEmptyDropDirectory(dragged);

                if (string.IsNullOrEmpty(destDirectory))
                {
                    MessageBox.Show("Не удалось определить папку назначения.");
                    return;
                }

                organizationData = OrganizationRepository.Load(settings);
                CourseTaskHelper.MoveCourseItem(coursesRoot, dragged.FullPath, destDirectory, organizationData);
                OrganizationRepository.Save(settings, organizationData);
                RefreshTreeView();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось переместить: " + ex.Message, "Перемещение",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            e.Handled = true;
        }

        private string ResolveEmptyDropDirectory(FileSystemItem dragged)
        {
            if (!string.IsNullOrEmpty(dragged.TeacherId))
                return CourseTaskHelper.GetTeacherRoot(coursesRoot, dragged.TeacherId);

            string teacherId = CourseTaskHelper.GetTeacherIdFromPath(coursesRoot, dragged.FullPath);
            if (!string.IsNullOrEmpty(teacherId))
                return CourseTaskHelper.GetTeacherRoot(coursesRoot, teacherId);

            if (UserSession.IsTeacher && _currentTeacher != null)
                return GetTeacherCoursesRoot(_currentTeacher);

            return null;
        }

        private FileSystemItem GetDropTargetItem(DragEventArgs e)
        {
            Point position = e.GetPosition(CoursesTreeView);
            if (VisualTreeHelper.HitTest(CoursesTreeView, position)?.VisualHit is not DependencyObject hit)
                return null;

            return GetTreeViewItemFromSource(hit)?.DataContext as FileSystemItem;
        }

        private static string GetDropTargetDirectory(FileSystemItem target)
        {
            if (target.IsTeacherNode)
                return target.FullPath;
            if (target.IsTask)
                return Path.GetDirectoryName(target.FullPath) ?? target.FullPath;
            return target.FullPath;
        }

        private bool CanDropItem(FileSystemItem dragged, FileSystemItem target)
        {
            if (dragged == null || dragged.IsTeacherNode)
                return false;

            if (target == null)
            {
                return !string.IsNullOrEmpty(ResolveEmptyDropDirectory(dragged));
            }

            if (string.Equals(dragged.FullPath, target.FullPath, StringComparison.OrdinalIgnoreCase))
                return false;

            if (CourseTaskHelper.IsDescendantPath(dragged.FullPath, target.FullPath))
                return false;

            string destDir = GetDropTargetDirectory(target);
            if (CourseTaskHelper.IsDescendantPath(dragged.FullPath, destDir))
                return false;

            if (target.IsTeacherNode)
                return true;

            if (target.IsTask)
                return false;

            return true;
        }

        private static TreeViewItem GetTreeViewItemFromSource(DependencyObject source)
        {
            while (source != null)
            {
                if (source is TreeViewItem treeViewItem)
                    return treeViewItem;
                source = VisualTreeHelper.GetParent(source);
            }
            return null;
        }
    }
}