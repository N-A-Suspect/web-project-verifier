using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class OrganizationWindow : Window
    {
        private readonly AppSettings _settings;
        private OrganizationData _data;
        private readonly bool _isAdmin;
        private readonly Teacher _teacherProfile;

        private class AssignmentRow
        {
            public TaskAssignment Source { get; set; }
            public string TaskTitle { get; set; }
            public string TeacherDisplay { get; set; }
            public string TargetDisplay { get; set; }
            public string DueDate { get; set; }
            public string AssignedAtDisplay { get; set; }
        }

        private class UnassignedTaskRow
        {
            public TaskModel Task { get; set; }
            public string Title => Task?.Title ?? "";
            public string Path => Task?.DirectoryName ?? "";
        }

        private class DeletedItemRow
        {
            public DeletedItemRecord Source { get; set; }
            public string OriginalName { get; set; }
            public string ItemKind { get; set; }
            public string TeacherName { get; set; }
            public string DeletedAtDisplay { get; set; }
            public string CurrentPath { get; set; }
        }

        public OrganizationWindow(AppSettings settings, bool isAdmin, Teacher teacherProfile = null)
        {
            InitializeComponent();
            _settings = settings;
            _isAdmin = isAdmin;
            _teacherProfile = teacherProfile;

            SyncPathText.Text = "Папка: " + OrganizationRepository.GetSyncRootPath(_settings);
            RoleText.Text = _isAdmin
                ? "Режим: администратор"
                : $"Режим: преподаватель — {_teacherProfile?.FullName}";

            if (!_isAdmin)
            {
                AdminTab.Visibility = Visibility.Collapsed;
                UnassignedTab.Visibility = Visibility.Collapsed;
                DeletedTab.Visibility = Visibility.Collapsed;
                MainTabs.SelectedIndex = 3;
            }
            else
            {
                ReassignTeacherBtn.Visibility = Visibility.Visible;
            }

            OrganizationRepository.StartWatching(_settings);
            OrganizationRepository.DataChanged += OnExternalDataChanged;

            Closed += (_, __) =>
            {
                OrganizationRepository.DataChanged -= OnExternalDataChanged;
            };

            ReloadData();
        }

        private void OnExternalDataChanged()
        {
            Dispatcher.Invoke(() =>
            {
                try { ReloadData(); }
                catch { }
            });
        }

        private void Reload_Click(object sender, RoutedEventArgs e) => ReloadData();

        private void ReloadData()
        {
            _data = OrganizationRepository.Load(_settings);
            CourseTaskHelper.RelocateOrphanedTasks(_settings.CoursesRootPath, _data);
            AdminPasswordBox.Text = _data.AdminPassword;

            GroupsGrid.ItemsSource = null;
            GroupsGrid.ItemsSource = _data.Groups.OrderBy(g => g.Name).ToList();

            var groupsForCombo = new List<StudentGroup> { new StudentGroup { Id = "", Name = "— все группы —" } };
            groupsForCombo.AddRange(_data.Groups.OrderBy(g => g.Name));
            StudentGroupFilter.ItemsSource = groupsForCombo;
            StudentGroupFilter.SelectedIndex = 0;

            RefreshStudentsGrid();
            SetupStudentGroupColumn();

            TeachersGrid.ItemsSource = null;
            TeachersGrid.ItemsSource = _data.Teachers.OrderBy(t => t.FullName).ToList();

            RefreshAssignmentsGrid();
            RefreshUnassignedGrid();
            RefreshDeletedGrid();
            UpdatedAtText.Text = string.IsNullOrWhiteSpace(_data.UpdatedAt)
                ? ""
                : "Обновлено: " + FormatDate(_data.UpdatedAt);

            GroupsGrid.IsReadOnly = !_isAdmin;
            StudentsGrid.IsReadOnly = !_isAdmin;
            TeachersGrid.IsReadOnly = !_isAdmin;
        }

        private void SetupStudentGroupColumn()
        {
            if (StudentsGrid.Columns.Count >= 5 && StudentsGrid.Columns[4] is DataGridComboBoxColumn groupColumn)
                groupColumn.ItemsSource = _data.Groups.OrderBy(g => g.Name).ToList();
        }

        private void RefreshStudentsGrid()
        {
            IEnumerable<Student> students = _data.Students;
            if (StudentGroupFilter.SelectedItem is StudentGroup filter && !string.IsNullOrEmpty(filter.Id))
                students = students.Where(s => s.GroupId == filter.Id);

            StudentsGrid.ItemsSource = null;
            StudentsGrid.ItemsSource = students.OrderBy(s => s.FullName).ToList();
        }

        private void StudentGroupFilter_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_data != null) RefreshStudentsGrid();
        }

        private void RefreshAssignmentsGrid()
        {
            IEnumerable<TaskAssignment> assignments = _data.Assignments;
            if (!_isAdmin && _teacherProfile != null)
                assignments = assignments.Where(a => a.TeacherId == _teacherProfile.Id);

            var rows = assignments.Select(a => new AssignmentRow
            {
                Source = a,
                TaskTitle = a.TaskTitle,
                TeacherDisplay = OrganizationRepository.GetTeacherName(_data, a.TeacherId),
                TargetDisplay = FormatTarget(a),
                DueDate = string.IsNullOrWhiteSpace(a.DueDate) ? "—" : a.DueDate,
                AssignedAtDisplay = FormatDate(a.AssignedAt)
            }).OrderByDescending(r => r.Source.AssignedAt).ToList();

            AssignmentsGrid.ItemsSource = null;
            AssignmentsGrid.ItemsSource = rows;
        }

        private string FormatTarget(TaskAssignment a)
        {
            if (a.TargetType == AssignmentTargetType.Group)
                return "Группа: " + OrganizationRepository.GetGroupName(_data, a.GroupId);

            if (a.StudentIds == null || a.StudentIds.Count == 0) return "Студенты: —";
            var names = a.StudentIds.Select(id => OrganizationRepository.GetStudentName(_data, id)).ToList();
            return "Студенты: " + string.Join(", ", names);
        }

        private static string FormatDate(string iso)
        {
            if (string.IsNullOrWhiteSpace(iso)) return "—";
            if (DateTime.TryParse(iso, out var dt))
                return dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            return iso;
        }

        private void CollectGridChanges()
        {
            if (_isAdmin)
            {
                _data.Groups = GroupsGrid.Items.Cast<StudentGroup>().ToList();
                _data.Students = StudentsGrid.Items.Cast<Student>().ToList();
                _data.Teachers = TeachersGrid.Items.Cast<Teacher>().ToList();
                _data.AdminPassword = AdminPasswordBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(_data.AdminPassword))
                    _data.AdminPassword = "admin";
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CollectGridChanges();
                OrganizationRepository.Save(_settings, _data);
                ReloadData();
                MessageBox.Show("Данные сохранены и синхронизированы.", "Сохранено", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка сохранения: " + ex.Message);
            }
        }

        private void AddGroup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new InputDialog("Название группы:", "Новая группа", "ИВТ-101");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.InputText)) return;

            _data.Groups.Add(new StudentGroup
            {
                Name = dialog.InputText.Trim(),
                Description = ""
            });
            GroupsGrid.ItemsSource = null;
            GroupsGrid.ItemsSource = _data.Groups.OrderBy(g => g.Name).ToList();
            SetupStudentGroupColumn();
        }

        private void DeleteGroup_Click(object sender, RoutedEventArgs e)
        {
            if (GroupsGrid.SelectedItem is not StudentGroup group) return;
            if (MessageBox.Show($"Удалить группу «{group.Name}»?", "Удаление", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

            _data.Groups.Remove(group);
            _data.Students.RemoveAll(s => s.GroupId == group.Id);
            _data.Assignments.RemoveAll(a => a.GroupId == group.Id);
            ReloadData();
        }

        private void AddStudent_Click(object sender, RoutedEventArgs e)
        {
            if (_data.Groups.Count == 0)
            {
                MessageBox.Show("Сначала создайте хотя бы одну группу.");
                return;
            }

            var dialog = new InputDialog("ФИО студента:", "Новый студент", "");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.InputText)) return;

            _data.Students.Add(new Student
            {
                FullName = dialog.InputText.Trim(),
                GroupId = _data.Groups[0].Id,
                Password = "1111"
            });
            RefreshStudentsGrid();
        }

        private void DeleteStudent_Click(object sender, RoutedEventArgs e)
        {
            if (StudentsGrid.SelectedItem is not Student student) return;
            if (MessageBox.Show($"Удалить студента «{student.FullName}»?", "Удаление", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

            _data.Students.Remove(student);
            foreach (var assignment in _data.Assignments)
            {
                assignment.StudentIds?.Remove(student.Id);
            }
            RefreshStudentsGrid();
        }

        private void AddTeacher_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new InputDialog("ФИО преподавателя:", "Новый преподаватель", "");
            dialog.Owner = this;
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.InputText)) return;

            string baseLogin = dialog.InputText.Trim().Split(' ')[0].ToLowerInvariant();
            _data.Teachers.Add(new Teacher
            {
                FullName = dialog.InputText.Trim(),
                Login = baseLogin,
                Password = "1111"
            });
            TeachersGrid.ItemsSource = null;
            TeachersGrid.ItemsSource = _data.Teachers.OrderBy(t => t.FullName).ToList();
        }

        private void DeleteTeacher_Click(object sender, RoutedEventArgs e)
        {
            if (TeachersGrid.SelectedItem is not Teacher teacher) return;
            if (MessageBox.Show($"Удалить преподавателя «{teacher.FullName}»?", "Удаление", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

            _data.Teachers.Remove(teacher);
            _data.Assignments.RemoveAll(a => a.TeacherId == teacher.Id);
            CourseTaskHelper.RelocateOrphanedTasks(_settings.CoursesRootPath, _data);
            OrganizationRepository.Save(_settings, _data);
            ReloadData();
        }

        private void RefreshUnassignedGrid()
        {
            if (!_isAdmin || UnassignedGrid == null) return;

            var tasks = CourseTaskHelper.LoadUnassignedTasks(_settings.CoursesRootPath);
            UnassignedGrid.ItemsSource = tasks.Select(t => new UnassignedTaskRow { Task = t }).ToList();
            UnassignedTeacherCombo.ItemsSource = _data.Teachers.Where(t => t.IsActive).OrderBy(t => t.FullName).ToList();
            if (UnassignedTeacherCombo.Items.Count > 0)
                UnassignedTeacherCombo.SelectedIndex = 0;
        }

        private void RefreshDeletedGrid()
        {
            if (!_isAdmin || DeletedGrid == null) return;

            _data.DeletedItems ??= new List<DeletedItemRecord>();
            var rows = _data.DeletedItems
                .OrderByDescending(d => d.DeletedAt)
                .Select(d => new DeletedItemRow
                {
                    Source = d,
                    OriginalName = d.OriginalName,
                    ItemKind = d.ItemKind,
                    TeacherName = string.IsNullOrWhiteSpace(d.TeacherName)
                        ? OrganizationRepository.GetTeacherName(_data, d.TeacherId)
                        : d.TeacherName,
                    DeletedAtDisplay = FormatDate(d.DeletedAt),
                    CurrentPath = d.CurrentRelativePath
                })
                .ToList();

            DeletedGrid.ItemsSource = rows;
        }

        private void RestoreDeleted_Click(object sender, RoutedEventArgs e)
        {
            if (DeletedGrid.SelectedItem is not DeletedItemRow row)
            {
                MessageBox.Show("Выберите элемент в корзине.");
                return;
            }

            try
            {
                CourseTaskHelper.RestoreDeletedItem(_settings.CoursesRootPath, row.Source, _data);
                OrganizationRepository.Save(_settings, _data);
                ReloadData();
                MessageBox.Show("Элемент восстановлен. Привязка к преподавателю сохранена.");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не удалось восстановить: " + ex.Message);
            }
        }

        private void ReassignAssignmentTeacher_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdmin) return;
            if (AssignmentsGrid.SelectedItem is not AssignmentRow row)
            {
                MessageBox.Show("Выберите назначение.");
                return;
            }

            var teachers = _data.Teachers.Where(t => t.IsActive).ToList();
            if (teachers.Count == 0)
            {
                MessageBox.Show("Нет активных преподавателей.");
                return;
            }

            var picker = new TeacherPickerDialog(teachers) { Title = "Новый преподаватель назначения" };
            picker.Owner = this;
            if (picker.ShowDialog() != true || picker.SelectedTeacher == null)
                return;

            row.Source.TeacherId = picker.SelectedTeacher.Id;
            int idx = _data.Assignments.FindIndex(a => a.Id == row.Source.Id);
            if (idx >= 0)
                _data.Assignments[idx] = row.Source;

            try
            {
                if (!string.IsNullOrWhiteSpace(row.Source.TaskDirectoryName))
                {
                    string taskPath = Path.Combine(_settings.CoursesRootPath, row.Source.TaskDirectoryName);
                    if (Directory.Exists(taskPath))
                        CourseTaskHelper.AssignTeacherToTask(_settings.CoursesRootPath, row.Source.TaskDirectoryName, picker.SelectedTeacher);
                }
            }
            catch { }

            OrganizationRepository.Save(_settings, _data);
            RefreshAssignmentsGrid();
            MessageBox.Show($"Назначение передано преподавателю {picker.SelectedTeacher.FullName}.");
        }

        private void LinkUnassignedTeacher_Click(object sender, RoutedEventArgs e)
        {
            if (UnassignedGrid.SelectedItem is not UnassignedTaskRow row || row.Task == null)
            {
                MessageBox.Show("Выберите задание из списка.");
                return;
            }

            if (UnassignedTeacherCombo.SelectedItem is not Teacher teacher)
            {
                MessageBox.Show("Выберите преподавателя.");
                return;
            }

            CourseTaskHelper.AssignTeacherToTask(_settings.CoursesRootPath, row.Task.DirectoryName, teacher);
            MessageBox.Show($"Задание «{row.Title}» привязано к {teacher.FullName}.");
            ReloadData();
        }

        private void AddAssignment_Click(object sender, RoutedEventArgs e)
        {
            CollectGridChanges();
            string teacherId = _isAdmin ? null : _teacherProfile?.Id;
            var dialog = new AssignmentDialog(_settings, _data, teacherId);
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                _data.Assignments.Add(dialog.Result);
                RefreshAssignmentsGrid();
            }
        }

        private void EditAssignment_Click(object sender, RoutedEventArgs e)
        {
            if (AssignmentsGrid.SelectedItem is not AssignmentRow row) return;
            if (!_isAdmin && row.Source.TeacherId != _teacherProfile?.Id)
            {
                MessageBox.Show("Можно редактировать только свои назначения.");
                return;
            }

            CollectGridChanges();
            var dialog = new AssignmentDialog(_settings, _data, _isAdmin ? null : _teacherProfile?.Id, row.Source);
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && dialog.Result != null)
            {
                int idx = _data.Assignments.FindIndex(a => a.Id == row.Source.Id);
                if (idx >= 0) _data.Assignments[idx] = dialog.Result;
                RefreshAssignmentsGrid();
            }
        }

        private void DeleteAssignment_Click(object sender, RoutedEventArgs e)
        {
            if (AssignmentsGrid.SelectedItem is not AssignmentRow row) return;
            if (!_isAdmin && row.Source.TeacherId != _teacherProfile?.Id)
            {
                MessageBox.Show("Можно удалять только свои назначения.");
                return;
            }

            if (MessageBox.Show($"Удалить назначение «{row.TaskTitle}»?", "Удаление", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _data.Assignments.RemoveAll(a => a.Id == row.Source.Id);
            RefreshAssignmentsGrid();
        }

        private void AppSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!_isAdmin) return;
            var settingsWin = new SettingsWindow();
            settingsWin.Owner = this;
            settingsWin.ShowDialog();
        }
    }
}
