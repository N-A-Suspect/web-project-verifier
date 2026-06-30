using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;

namespace SiteBuilderApp.Core
{
    public class MySqlServerManager
    {
        private System.Diagnostics.Process _mysqlProcess;
        public int Port { get; set; } = 3306;

        /// <summary>
        /// Запускает локальный сервер MariaDB/MySQL
        /// </summary>
        public void StartServer(string mysqlBinPath, string dataPath)
        {
            string mysqldPath = Path.Combine(mysqlBinPath, "mysqld.exe");
            if (!File.Exists(mysqldPath))
                throw new FileNotFoundException("mysqld.exe не найден. Проверьте папку MariaDB/bin.", mysqldPath);

            if (_mysqlProcess != null && !_mysqlProcess.HasExited)
                return; // Уже запущен

            // Инициализация базы данных, если папка data пуста или не существует
            if (!Directory.Exists(dataPath) || Directory.GetFiles(dataPath).Length == 0)
            {
                if (!Directory.Exists(dataPath))
                    Directory.CreateDirectory(dataPath);

                string installDbPath = Path.Combine(mysqlBinPath, "mysql_install_db.exe");
                if (File.Exists(installDbPath))
                {
                    var installInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = installDbPath,
                        Arguments = $"--datadir=\"{dataPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var installProcess = System.Diagnostics.Process.Start(installInfo))
                    {
                        installProcess.WaitForExit();
                    }
                }
                else
                {
                    // Fallback for MySQL 5.7+ / 8.0+
                    var initInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = mysqldPath,
                        Arguments = $"--initialize-insecure --datadir=\"{dataPath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var initProcess = System.Diagnostics.Process.Start(initInfo))
                    {
                        initProcess.WaitForExit();
                    }
                }
            }

            // Проверяем, свободен ли порт
            bool portOccupied = false;
            try
            {
                using (var client = new TcpClient())
                {
                    var result = client.BeginConnect("127.0.0.1", Port, null, null);
                    var success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(1));
                    if (success)
                    {
                        client.EndConnect(result);
                        portOccupied = true;
                        Debug.WriteLine($"MySQL: Порт {Port} уже занят. Попытка запуска может не потребоваться или завершиться ошибкой.");
                        // ВРЕМЕННО: Не бросаем исключение, как просил пользователь
                    }
                }
            }
            catch (SocketException)
            {
                // Порт свободен, всё отлично
            }

            if (portOccupied)
            {
                // Если порт занят, возможно сервер уже запущен другим процессом (XAMPP и тд)
                // Мы просто попробуем подождать, вдруг это наш прошлый зависший процесс
                // Но пользователь просил "отключить уведомление", так что мы просто идем дальше
            }

            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = mysqldPath,
                // Указываем консольный режим, путь к папке с базами данных и привязку к localhost
                Arguments = $"--console --datadir=\"{dataPath}\" --port={Port} --bind-address=127.0.0.1",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _mysqlProcess = new System.Diagnostics.Process { StartInfo = startInfo };

            // Читаем логи БД в фоне (полезно для отладки)
            _mysqlProcess.OutputDataReceived += (s, e) => { if (e.Data != null) Debug.WriteLine("MySQL: " + e.Data); };
            _mysqlProcess.ErrorDataReceived += (s, e) => { if (e.Data != null) Debug.WriteLine("MySQL ERR: " + e.Data); };

            _mysqlProcess.Start();
            _mysqlProcess.BeginOutputReadLine();
            _mysqlProcess.BeginErrorReadLine();

            // Ждем пока порт станет доступен (до 15 секунд)
            bool isUp = false;
            for (int i = 0; i < 30; i++)
            {
                if (_mysqlProcess.HasExited)
                {
                    throw new Exception("Сервер MySQL неожиданно завершил работу сразу после запуска. Проверьте логи или убедитесь, что папка MariaDB/data не повреждена.");
                }

                try
                {
                    using (var client = new TcpClient())
                    {
                        var result = client.BeginConnect("127.0.0.1", Port, null, null);
                        var success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(500));
                        if (success)
                        {
                            client.EndConnect(result);
                            isUp = true;
                            break;
                        }
                    }
                }
                catch
                {
                    // Игнорируем ошибки подключения и пробуем снова
                }
                System.Threading.Thread.Sleep(500);
            }

            if (!isUp)
            {
                throw new Exception("Сервер MySQL запущен, но не отвечает на запросы. Возможно, инициализация занимает слишком много времени.");
            }
        }

        /// <summary>
        /// Полностью сбрасывает базу данных (удаляет все данные и инициализирует заново)
        /// </summary>
        public void ResetDatabase(string mysqlBinPath, string dataPath)
        {
            StopServer(mysqlBinPath);

            if (Directory.Exists(dataPath))
            {
                try
                {
                    // Пытаемся удалить папку data целиком
                    IOUtils.DeleteDirectoryRobust(dataPath);
                }
                catch (Exception ex)
                {
                    throw new Exception($"Не удалось очистить папку данных MySQL: {ex.Message}. Убедитесь, что никакие процессы не используют файлы в {dataPath}.");
                }
            }

            // Запускаем сервер заново, он сам инициализируется если папка пуста
            StartServer(mysqlBinPath, dataPath);
        }

        /// <summary>
        /// Пытается исправить ошибки InnoDB, удаляя лог-файлы
        /// </summary>
        public void FixDatabase(string mysqlBinPath, string dataPath)
        {
            StopServer(mysqlBinPath);

            // Удаляем файлы, которые часто вызывают рассинхрон InnoDB
            string[] filesToFix = { "ibdata1", "ib_logfile0", "ib_logfile1", "multi-master.info" };
            foreach (var fileName in filesToFix)
            {
                string filePath = Path.Combine(dataPath, fileName);
                if (File.Exists(filePath))
                {
                    try { File.Delete(filePath); } catch { }
                }
            }

            StartServer(mysqlBinPath, dataPath);
        }

        /// <summary>
        /// Мягко останавливает сервер
        /// </summary>
        public void StopServer(string mysqlBinPath)
        {
            if (_mysqlProcess != null && !_mysqlProcess.HasExited)
            {
                string mysqladminPath = Path.Combine(mysqlBinPath, "mysqladmin.exe");
                if (File.Exists(mysqladminPath))
                {
                    // Мягкая остановка (shutdown) - обязательно для БД, чтобы не сломать таблицы!
                    var stopInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = mysqladminPath,
                        Arguments = $"-u root shutdown",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var stopProcess = System.Diagnostics.Process.Start(stopInfo))
                    {
                        stopProcess.WaitForExit(5000); // Ждем до 5 секунд
                    }
                }

                // Если процесс всё еще висит - убиваем жестко
                if (!_mysqlProcess.HasExited)
                {
                    _mysqlProcess.Kill(true);
                }

                _mysqlProcess.Dispose();
                _mysqlProcess = null;
            }
        }
    }
}
