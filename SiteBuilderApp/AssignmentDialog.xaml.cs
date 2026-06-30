using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class AssignmentDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly OrganizationData _data;
        private readonly TaskAssignment _existing;
        private readonly string _fixedTeacherId;
        private readonly string _preselectedTaskPath;

        public TaskAssignment Result { get; private set; }

        public AssignmentDialog(
            AppSettings settings,
            OrganizationData data,
            string fixedTeacherId = null,
            TaskAssignment existing = null,
            string preselectedTaskPath = null)
        {
            InitializeComponent();
            _settings = settings;
            _data = data;
            _fixedTeacherId = fixedTeacherId;
            _existing = existing;
            _preselectedTaskPath = preselectedTaskPath;

            LoadTasks();
            LoadTeachers();
            LoadGroups();
            LoadStudents();

            if (_existing != null)
            {
                Title = "Редактирование назначения";
                SelectTask(_existing.TaskDirectoryName);
                SelectTeacher(_existing.TeacherId);

                if (_existing.TargetType == AssignmentTargetType.Students)
                {
                    StudentsTargetRadio.IsChecked = true;
                    if (StudentsList?.Items != null)
                    {
                        foreach (var item in StudentsList.Items.Cast<Student>())
                        {
                            if (_existing.StudentIds != null && _existing.StudentIds.Contains(item.Id))
                                StudentsList.SelectedItems.Add(item);
                        }
                    }
                }
                else
                {
                    GroupTargetRadio.IsChecked = true;
                    GroupCombo.SelectedItem = _data.Groups.FirstOrDefault(g => g.Id == _existing.GroupId);
                }

                DueDateBox.Text = _existing.DueDate ?? "";
                NotesBox.Text = _existing.Notes ?? "";
            }
            else
            {
                if (!string.IsNullOrEmpty(_fixedTeacherId))
                {
                    SelectTeacher(_fixedTeacherId);
                    TeacherCombo.IsEnabled = false;
                }

                if (!string.IsNullOrEmpty(_preselectedTaskPath))
                    SelectTask(_preselectedTaskPath);
            }

            TargetType_Changed(null, null);
        }

        private void LoadTasks()
        {
            var tasks = new List<TaskModel>();
            string root = _settings.CoursesRootPath;
            if (Directory.Exists(root))
                ScanTasks(root, tasks);

            if (!string.IsNullOrEmpty(_fixedTeacherId))
            {
                tasks = tasks
                    .Where(t => CourseTaskHelper.BelongsToTeacher(t, _fixedTeacherId))
                    .ToList();
            }

            TaskCombo.ItemsSource = tasks.OrderBy(t => t.Title).ToList();
            if (TaskCombo.Items.Count > 0 && TaskCombo.SelectedItem == null)
                TaskCombo.SelectedIndex = 0;
        }

        private void ScanTasks(string dir, List<TaskModel> tasks)
        {
            foreach (var sub in Directory.GetDirectories(dir))
            {
                string folderName = Path.GetFileName(sub);
                if (folderName.StartsWith(".")) continue;

                string config = Path.Combine(sub, "task.json");
                if (File.Exists(config))
                {
                    try
                    {
                        var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(config));
                        if (task != null)
                        {
                            task.DirectoryName = Path.GetRelativePath(_settings.CoursesRootPath, sub);
                            tasks.Add(task);
                        }
                    }
                    catch { }
                }
                else
                {
                    ScanTasks(sub, tasks);
                }
            }
        }

        private void LoadTeachers()
        {
            TeacherCombo.ItemsSource = _data.Teachers.Where(t => t.IsActive).OrderBy(t => t.FullName).ToList();
        }

        private void LoadGroups()
        {
            GroupCombo.ItemsSource = _data.Groups.OrderBy(g => g.Name).ToList();
        }

        private void LoadStudents()
        {
            StudentsList.ItemsSource = _data.Students.OrderBy(s => s.FullName).ToList();
        }

        private void SelectTask(string directoryName)
        {
            if (string.IsNullOrEmpty(directoryName)) return;
            if (TaskCombo.ItemsSource is IEnumerable<TaskModel> tasks)
            {
                var match = tasks.FirstOrDefault(t =>
                    string.Equals(t.DirectoryName, directoryName, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    TaskCombo.SelectedItem = match;
            }
        }

        private void SelectTeacher(string teacherId)
        {
            if (TeacherCombo.ItemsSource is IEnumerable<Teacher> teachers)
                TeacherCombo.SelectedItem = teachers.FirstOrDefault(t => t.Id == teacherId);
        }

        private void TargetType_Changed(object sender, RoutedEventArgs e)
        {
            if (GroupTargetRadio == null || GroupCombo == null || StudentsList == null)
                return;

            bool groupMode = GroupTargetRadio.IsChecked == true;
            GroupCombo.Visibility = groupMode ? Visibility.Visible : Visibility.Collapsed;
            StudentsList.Visibility = groupMode ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (TaskCombo.SelectedItem is not TaskModel task || string.IsNullOrWhiteSpace(task.DirectoryName))
            {
                MessageBox.Show("Выберите задание из списка.", "Назначение", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (TeacherCombo.SelectedItem is not Teacher teacher)
            {
                MessageBox.Show("Выберите преподавателя.");
                return;
            }

            var assignment = _existing ?? new TaskAssignment();
            assignment.TaskDirectoryName = task.DirectoryName;
            assignment.TaskTitle = task.Title ?? task.DirectoryName;
            assignment.TeacherId = teacher.Id;
            assignment.DueDate = DueDateBox.Text?.Trim() ?? "";
            assignment.Notes = NotesBox.Text?.Trim() ?? "";

            if (GroupTargetRadio.IsChecked == true)
            {
                if (GroupCombo.SelectedItem is not StudentGroup group)
                {
                    MessageBox.Show("Выберите группу.");
                    return;
                }

                assignment.TargetType = AssignmentTargetType.Group;
                assignment.GroupId = group.Id;
                assignment.StudentIds = new List<string>();
            }
            else
            {
                if (StudentsList?.SelectedItems == null || StudentsList.SelectedItems.Count == 0)
                {
                    MessageBox.Show("Выберите хотя бы одного студента.");
                    return;
                }

                var selectedStudents = StudentsList.SelectedItems.Cast<Student>().ToList();
                assignment.TargetType = AssignmentTargetType.Students;
                assignment.GroupId = "";
                assignment.StudentIds = selectedStudents.Select(s => s.Id).ToList();
            }

            if (_existing == null)
                assignment.AssignedAt = DateTime.Now.ToString("o");

            Result = assignment;
            DialogResult = true;
        }
    }
}
