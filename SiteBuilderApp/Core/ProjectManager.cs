using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SiteBuilderApp.Core
{
    public class ProjectManager
    {
        public string CurrentProjectPath { get; private set; }

        /// <summary>
        /// Проверяет, существует ли проект по указанному пути
        /// </summary>
        public bool ProjectExists(string path)
        {
            return Directory.Exists(path) && File.Exists(Path.Combine(path, "index.php"));
        }

        /// <summary>
        /// Создаёт новый проект (папки + базовые файлы)
        /// </summary>
        public void CreateNewProject(string parentPath, string projectName)
        {
            string projectPath = Path.Combine(parentPath, projectName);
            if (Directory.Exists(projectPath))
                throw new IOException("Папка проекта уже существует.");

            // создаём структуру
            Directory.CreateDirectory(projectPath);
            Directory.CreateDirectory(Path.Combine(projectPath, "css"));
            Directory.CreateDirectory(Path.Combine(projectPath, "js"));
            Directory.CreateDirectory(Path.Combine(projectPath, "img"));

            // создаём index.php
            string indexPath = Path.Combine(projectPath, "index.php");
            string indexContent = $@"<?php
// Автоматически сгенерировано
?><!doctype html>
<html>
<head>
    <meta charset=""utf-8"">
    <title>{projectName}</title>
    <link rel=""stylesheet"" href=""css/style.css"">
</head>
<body>
    <h1>Добро пожаловать в {projectName}</h1>
</body>
</html>";

            File.WriteAllText(indexPath, indexContent);

            // пустой css
            File.WriteAllText(Path.Combine(projectPath, "css", "style.css"), "/* Стили проекта */");

            CurrentProjectPath = projectPath;
        }

        /// <summary>
        /// Открывает существующий проект
        /// </summary>
        public void OpenProject(string projectPath)
        {
            if (!ProjectExists(projectPath))
                throw new DirectoryNotFoundException("Проект не найден или отсутствует index.php");

            CurrentProjectPath = projectPath;
        }
    }
}
