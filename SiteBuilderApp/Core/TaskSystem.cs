using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;

namespace SiteBuilderApp.Core
{
    public class TaskAttachment
    {
        public string FileName { get; set; }
        public string RelativePath { get; set; }
    }

    public class CourseModel
    {
        public string Title { get; set; } = "";
        public string TeacherId { get; set; } = "";
        public string TeacherName { get; set; } = "";
    }

    public class TopicModel
    {
        public string Title { get; set; } = "";
        public string TeacherId { get; set; } = "";
        public string TeacherName { get; set; } = "";
    }

    public class DeletedItemRecord
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string OriginalName { get; set; } = "";
        public string OriginalRelativePath { get; set; } = "";
        public string CurrentRelativePath { get; set; } = "";
        public string TeacherId { get; set; } = "";
        public string TeacherName { get; set; } = "";
        public string ItemKind { get; set; } = "";
        public string DeletedAt { get; set; } = "";
    }

    public class TaskModel
    {
        public string Title { get; set; } = "Новая задача";
        public string Description { get; set; } = "";
        public string DirectoryName { get; set; } = ""; // Имя папки внутри /Tasks или /Courses/CourseName
        public string TimeLimit { get; set; } = "Не указано"; // Время выполнения (например, "2 часа")
        public string Complexity { get; set; } = "Средняя"; // Сложность (например, "Легко", "Средне", "Сложно")
        public string JsTests { get; set; } = ""; // JavaScript код для проверки функционала
        public List<TaskAttachment> Attachments { get; set; } = new List<TaskAttachment>();

        // Настройки автоматической проверки
        public bool DomCheckEnabled { get; set; } = false;
        public bool DomCheckStrict { get; set; } = true;

        public bool CssCheckEnabled { get; set; } = false;
        public bool CssCheckVisual { get; set; } = false;

        public bool JsCheckEnabled { get; set; } = false;
        public bool JsAutoCompareEnabled { get; set; } = true;

        public bool PhpCheckEnabled { get; set; } = false;
        public bool PhpCheckSyntax { get; set; } = true;
        public bool PhpAutoCompareEnabled { get; set; } = true;
        public bool PhpStrictComparison { get; set; } = true; // Если false, то допускается различие в тексте (например, даты из БД)
        public string PhpTests { get; set; } = ""; // PHP код для проверки серверной логики

        // Привязка к преподавателю (синхронизируется через organization.json)
        public string TeacherId { get; set; } = "";
        public string TeacherName { get; set; } = "";
    }

    public class AppSettings
    {
        public string CoursesRootPath { get; set; }
        public string OrganizationSyncPath { get; set; }
        public string SubmissionsRootPath { get; set; }
        public string TeacherPassword { get; set; } = "1111";
        public string GeminiApiKey { get; set; } = "";
        public int MySqlPort { get; set; } = 3306;

        // PostgreSQL settings
        public string PgHost { get; set; } = "localhost";
        public int PgPort { get; set; } = 5432;
        public string PgDatabase { get; set; } = "sitebuilder";
        public string PgUser { get; set; } = "postgres";
        public string PgPassword { get; set; } = "";
        public bool UsePostgre { get; set; } = false; // Flag to switch between SQLite and Postgre
    }

    public static class SettingsManager
    {
        private static string SettingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

        public static AppSettings Load()
        {
            if (File.Exists(SettingsPath))
            {
                try
                {
                    var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                    if (settings != null)
                    {
                        if (string.IsNullOrEmpty(settings.TeacherPassword)) settings.TeacherPassword = "1111";
                        return settings;
                    }
                }
                catch { }
            }
            return new AppSettings
            {
                CoursesRootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Courses"),
                SubmissionsRootPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Submissions"),
                TeacherPassword = "1111"
            };
        }

        public static void Save(AppSettings settings)
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
        }
    }

    public class FileSystemItem
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public bool IsTask { get; set; }
        public bool IsCourse { get; set; }
        public bool IsTopic { get; set; }
        public bool IsTeacherNode { get; set; }
        public string TeacherId { get; set; } = "";
        public TaskModel TaskData { get; set; }
        public List<FileSystemItem> Children { get; set; } = new List<FileSystemItem>();
    }

    public static class IOUtils
    {
        public static void DeleteDirectoryRobust(string target_dir)
        {
            if (!Directory.Exists(target_dir)) return;

            string[] files = Directory.GetFiles(target_dir);
            string[] dirs = Directory.GetDirectories(target_dir);

            foreach (string file in files)
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }

            foreach (string dir in dirs)
            {
                DeleteDirectoryRobust(dir);
            }

            Directory.Delete(target_dir, false);
        }

        public static void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }

            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string folderName = Path.GetFileName(subDir);
                if (folderName.StartsWith(".") || folderName == "node_modules" || folderName == "vendor" || folderName == "bin" || folderName == "obj")
                    continue;

                CopyDirectory(subDir, Path.Combine(destDir, folderName));
            }
        }
    }

    // Простая защита файлов (AES)
    public static class TaskProtector
    {
        private static string _key = null;

        private static string GetKey()
        {
            if (_key != null) return _key;

            string keyFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "encryption_key.txt");
            if (File.Exists(keyFilePath))
            {
                _key = File.ReadAllText(keyFilePath).Trim();
            }
            else
            {
                _key = "DiplomaProject2024_SecretKey!"; // Fallback key
            }
            return _key;
        }

        public static void EncryptFile(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            byte[] encrypted = Encrypt(bytes);
            File.WriteAllBytes(filePath + ".enc", encrypted);
            File.Delete(filePath); // Удаляем оригинал
        }

        public static byte[] Decrypt(byte[] data)
        {
            using (Aes aes = Aes.Create())
            {
                var key = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(GetKey()));
                aes.Key = key;
                aes.IV = new byte[16]; // Для простоты обнулим, в идеале нужен соль
                using (var decryptor = aes.CreateDecryptor())
                    return decryptor.TransformFinalBlock(data, 0, data.Length);
            }
        }

        public static byte[] Encrypt(byte[] data)
        {
            using (Aes aes = Aes.Create())
            {
                var key = SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(GetKey()));
                aes.Key = key;
                aes.IV = new byte[16];
                using (var encryptor = aes.CreateEncryptor())
                    return encryptor.TransformFinalBlock(data, 0, data.Length);
            }
        }
    }
}