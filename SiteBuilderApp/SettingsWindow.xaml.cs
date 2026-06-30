using System.IO;
using System.Windows;
using Microsoft.Win32;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class SettingsWindow : Window
    {
        private AppSettings _settings;

        public SettingsWindow()
        {
            InitializeComponent();
            _settings = SettingsManager.Load();
            CoursesPathBox.Text = _settings.CoursesRootPath;
            OrganizationPathBox.Text = string.IsNullOrWhiteSpace(_settings.OrganizationSyncPath)
                ? OrganizationRepository.GetSyncRootPath(_settings)
                : _settings.OrganizationSyncPath;
            SubmissionsPathBox.Text = string.IsNullOrWhiteSpace(_settings.SubmissionsRootPath)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Submissions")
                : _settings.SubmissionsRootPath;
            
            PgHostBox.Text = _settings.PgHost;
            PgPortBox.Text = _settings.PgPort.ToString();
            PgDbBox.Text = _settings.PgDatabase;
            PgUserBox.Text = _settings.PgUser;
            PgPassBox.Password = _settings.PgPassword;

            MySqlPortBox.Text = _settings.MySqlPort.ToString();
            GeminiApiKeyBox.Text = _settings.GeminiApiKey;
        }

        private void BrowseCourses_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Выберите папку с курсами" };
            if (dialog.ShowDialog() == true)
                CoursesPathBox.Text = dialog.FolderName;
        }

        private void BrowseOrganization_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Выберите общую папку синхронизации организации" };
            if (dialog.ShowDialog() == true)
                OrganizationPathBox.Text = dialog.FolderName;
        }

        private void BrowseSubmissions_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Выберите папку для хранения архива ответов студентов" };
            if (dialog.ShowDialog() == true)
                SubmissionsPathBox.Text = dialog.FolderName;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            _settings.CoursesRootPath = CoursesPathBox.Text;
            _settings.OrganizationSyncPath = OrganizationPathBox.Text.Trim();
            _settings.SubmissionsRootPath = SubmissionsPathBox.Text.Trim();
            _settings.GeminiApiKey = GeminiApiKeyBox.Text.Trim();

            _settings.PgHost = PgHostBox.Text.Trim();
            if (int.TryParse(PgPortBox.Text, out int port))
                _settings.PgPort = port;
            _settings.PgDatabase = PgDbBox.Text.Trim();
            _settings.PgUser = PgUserBox.Text.Trim();
            _settings.PgPassword = PgPassBox.Password;

            if (int.TryParse(MySqlPortBox.Text.Trim(), out int mysqlPort))
                _settings.MySqlPort = mysqlPort;
            
            // Если указан хост, автоматически включаем режим PostgreSQL
            _settings.UsePostgre = !string.IsNullOrWhiteSpace(_settings.PgHost);

            SettingsManager.Save(_settings);
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
