using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class LoginWindow : Window
    {
        private AppSettings _settings;
        private OrganizationData _organization;

        public LoginWindow()
        {
            InitializeComponent();
            LoadOrganizationData();
        }

        private void LoadOrganizationData()
        {
            _settings = SettingsManager.Load();
            _organization = OrganizationRepository.Load(_settings);
            CourseTaskHelper.RelocateOrphanedTasks(_settings.CoursesRootPath, _organization);

            var groups = _organization.Groups.OrderBy(g => g.Name).ToList();
            StudentGroupCombo.ItemsSource = groups;
            if (groups.Count > 0)
                StudentGroupCombo.SelectedIndex = 0;

            TeacherCombo.ItemsSource = _organization.Teachers.Where(t => t.IsActive).OrderBy(t => t.FullName).ToList();
            if (TeacherCombo.Items.Count > 0)
                TeacherCombo.SelectedIndex = 0;
        }

        private void StudentGroupCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (StudentGroupCombo.SelectedItem is not StudentGroup group)
            {
                StudentCombo.ItemsSource = null;
                return;
            }

            StudentCombo.ItemsSource = _organization.Students
                .Where(s => s.GroupId == group.Id)
                .OrderBy(s => s.FullName)
                .ToList();
            if (StudentCombo.Items.Count > 0)
                StudentCombo.SelectedIndex = 0;
        }

        private void PasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                if (LoginTabs.SelectedItem is TabItem selectedTab)
                {
                    if (selectedTab.Header?.ToString() == "Студент") StudentLogin_Click(null, null);
                    else if (selectedTab.Header?.ToString() == "Преподаватель") TeacherLogin_Click(null, null);
                    else if (selectedTab.Header?.ToString() == "Организация") AdminLogin_Click(null, null);
                }
            }
        }

        private void StudentLogin_Click(object sender, RoutedEventArgs e)
        {
            if (StudentCombo.SelectedItem is not Student selected)
            {
                MessageBox.Show("Выберите студента.");
                return;
            }

            var student = OrganizationRepository.AuthenticateStudent(_organization, selected.Id, StudentPasswordBox.Password);
            if (student == null)
            {
                MessageBox.Show("Неверный пароль.");
                StudentPasswordBox.Clear();
                return;
            }

            UserSession.SignInStudent(student);
            DialogResult = true;
        }

        private void TeacherLogin_Click(object sender, RoutedEventArgs e)
        {
            if (TeacherCombo.SelectedItem is not Teacher selected)
            {
                MessageBox.Show("Выберите преподавателя.");
                return;
            }

            var teacher = OrganizationRepository.AuthenticateTeacher(_organization, selected.Login, TeacherPasswordBox.Password);
            if (teacher == null)
            {
                MessageBox.Show("Неверный пароль.");
                TeacherPasswordBox.Clear();
                return;
            }

            UserSession.SignInTeacher(teacher);
            DialogResult = true;
        }

        private void AdminLogin_Click(object sender, RoutedEventArgs e)
        {
            if (!OrganizationRepository.VerifyAdminPassword(_organization, AdminPasswordBox.Password))
            {
                MessageBox.Show("Неверный пароль администратора.");
                AdminPasswordBox.Clear();
                return;
            }

            UserSession.SignInAdministrator();
            DialogResult = true;
        }

        private void ExitApp_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
