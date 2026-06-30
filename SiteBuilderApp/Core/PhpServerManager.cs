using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows;

namespace SiteBuilderApp.Core
{
    internal class PhpServerManager
    {
        private Process _phpProcess;
        public int Port { get; private set; } = 8080;

        /// <summary>
        /// Запускает локальный PHP-сервер для указанной папки проекта
        /// </summary>
        public void StartServer(string phpPath, string projectPath)
        {
            if (!File.Exists(phpPath))
                throw new FileNotFoundException("php.exe не найден", phpPath);

            if (_phpProcess != null && !_phpProcess.HasExited)
                StopServer();

            Port = GetFreePort();


            var startInfo = new ProcessStartInfo
            {
                FileName = phpPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            string routerPath = Path.Combine(projectPath, "router.php");
            string phpIniPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Php", "php.ini");

            if (File.Exists(routerPath))
            {
                startInfo.Arguments = $"-S localhost:{Port} -t \"{projectPath}\" \"{routerPath}\" -c \"{phpIniPath}\"";
            }
            else
            {
                startInfo.Arguments = $"-S localhost:{Port} -t \"{projectPath}\" -c \"{phpIniPath}\"";
            }

            _phpProcess = new Process { StartInfo = startInfo };
            _phpProcess.OutputDataReceived += (s, e) => { if (e.Data != null) Console.WriteLine(e.Data); };
            _phpProcess.ErrorDataReceived += (s, e) => { if (e.Data != null) Console.WriteLine("ERROR: " + e.Data); };
            _phpProcess.Start();
            _phpProcess.BeginOutputReadLine();
            _phpProcess.BeginErrorReadLine();


        }

        /// <summary>
        /// Останавливает сервер
        /// </summary>
        public void StopServer()
        {
            if (_phpProcess != null && !_phpProcess.HasExited)
            {
                _phpProcess.Kill(true);
                _phpProcess.Dispose();
                _phpProcess = null;
            }
        }

        /// <summary>
        /// Находит свободный порт на локальном компьютере
        /// </summary>
        private int GetFreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
