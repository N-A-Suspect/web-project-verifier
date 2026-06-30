using System.Windows;
using SiteBuilderApp.Core;

namespace SiteBuilderApp
{
    public partial class App : Application
    {
        public static System.Diagnostics.Process SidecarProcess { get; private set; }

        public static void StartAiSidecar()
        {
            if (SidecarProcess != null && !SidecarProcess.HasExited) return;
            try
            {
                string currentDir = AppDomain.CurrentDomain.BaseDirectory;
                string serverPath = "";
                for (int i = 0; i < 5; i++)
                {
                    string checkPath = System.IO.Path.Combine(currentDir, "server.ts");
                    if (System.IO.File.Exists(checkPath))
                    {
                        serverPath = checkPath;
                        break;
                    }
                    currentDir = System.IO.Directory.GetParent(currentDir)?.FullName;
                    if (currentDir == null) break;
                }

                if (string.IsNullOrEmpty(serverPath)) return;

                var appSettings = SettingsManager.Load();

                // Проверяем наличие node_modules, чтобы не запускать npm install каждый раз
                string nodeModulesPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(serverPath), "node_modules");
                string installCmd = System.IO.Directory.Exists(nodeModulesPath) ? "" : "npm install @google/genai && npm install && ";

                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {installCmd}npx -y ts-node \"{serverPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true, // Скрываем окно консоли
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(serverPath)
                };

                if (!string.IsNullOrEmpty(appSettings.GeminiApiKey))
                {
                    startInfo.EnvironmentVariables["GEMINI_API_KEY"] = appSettings.GeminiApiKey;
                }

                SidecarProcess = new System.Diagnostics.Process { StartInfo = startInfo };
                SidecarProcess.Start();
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ShowLoginOrMain();
        }

        private void ShowLoginOrMain()
        {
            var login = new LoginWindow();
            bool? ok = login.ShowDialog();
            if (ok != true)
            {
                Shutdown();
                return;
            }

            var main = new MainWindow();
            main.Closed += MainWindow_Closed;
            MainWindow = main;

            if (UserSession.IsAdministrator)
            {
                var settings = SettingsManager.Load();
                var orgWin = new OrganizationWindow(settings, isAdmin: true);
                orgWin.Show(); // Открываем панель организации сразу, не блокируя приложение
            }

            main.Show();
        }

        private void MainWindow_Closed(object sender, System.EventArgs e)
        {
            if (UserSession.WantsLogout)
            {
                UserSession.Clear();
                ShowLoginOrMain();
                return;
            }

            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (SidecarProcess != null && !SidecarProcess.HasExited)
                {
                    SidecarProcess.Kill(true);
                }
            }
            catch { }
            base.OnExit(e);
        }
    }
}
