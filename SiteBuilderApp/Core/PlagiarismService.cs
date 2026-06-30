using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SiteBuilderApp.Core
{
    public class PlagiarismResult
    {
        public double Score { get; set; }
        public List<string> LogLines { get; set; } = new List<string>();
    }

    public static class PlagiarismService
    {
        private static readonly string[] ExecutableExtensions = { ".html", ".htm", ".css", ".js", ".php", ".py", ".sql", ".java", ".cpp", ".c", ".cs", ".txt" };
        private static readonly string[] IgnoredFolders = { "node_modules", "vendor", "dist", ".git", ".next", "bin", "obj", "build", "Migrations" };

        public static PlagiarismResult CompareProjects(string path1, string path2)
        {
            var result = new PlagiarismResult();
            if (string.IsNullOrEmpty(path1) || string.IsNullOrEmpty(path2)) return result;
            if (!Directory.Exists(path1) || !Directory.Exists(path2)) return result;

            List<string> ignored1 = new List<string>();
            List<string> ignored2 = new List<string>();
            var files1 = GetProjectFiles(path1, ignored1);
            var files2 = GetProjectFiles(path2, ignored2);

            result.LogLines.Add($"--- Сравнение проектов ---");
            result.LogLines.Add($"Проект 1: {path1} ({files1.Count} файлов)");
            if (ignored1.Count > 0) result.LogLines.Add($"  (Игнорировано {ignored1.Count} файлов по расширению или папке)");
            result.LogLines.Add($"Проект 2: {path2} ({files2.Count} файлов)");
            if (ignored2.Count > 0) result.LogLines.Add($"  (Игнорировано {ignored2.Count} файлов по расширению или папке)");

            if (files1.Count == 0 || files2.Count == 0)
            {
                result.LogLines.Add("Один из проектов не содержит исполняемых файлов для проверки.");
                return result;
            }

            // Pre-normalize all files and cache content
            var contentCache1 = new Dictionary<string, string>();
            var contentCache2 = new Dictionary<string, string>();

            foreach (var f in files1) contentCache1[f.Key] = NormalizeContent(File.ReadAllText(f.Value));
            foreach (var f in files2) contentCache2[f.Key] = NormalizeContent(File.ReadAllText(f.Value));

            // Remove empty files after normalization
            var keys1 = contentCache1.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
            var keys2 = contentCache2.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();

            if (keys1.Count == 0 || keys2.Count == 0)
            {
                result.LogLines.Add("После нормализации (удаления комментариев и пробелов) значимого кода не осталось.");
                return result;
            }

            double sumSim1 = 0;
            result.LogLines.Add("\nДетали по файлам Проекта 1:");
            foreach (var k1 in keys1)
            {
                double max = 0;
                string bestMatch = "";
                string ext1 = Path.GetExtension(k1);
                foreach (var k2 in keys2)
                {
                    if (Path.GetExtension(k2) == ext1)
                    {
                        double sim = CalculateSimilarity(contentCache1[k1], contentCache2[k2]);
                        if (sim > max)
                        {
                            max = sim;
                            bestMatch = k2;
                        }
                        if (max >= 0.99) break;
                    }
                }
                sumSim1 += max;
                if (max > 0.1)
                {
                    result.LogLines.Add($"  [OK] {k1} -> {bestMatch}: {(max * 100):F1}%");
                }
                else
                {
                    result.LogLines.Add($"  [NO] {k1}: совпадений нет");
                }
            }

            double sumSim2 = 0;
            foreach (var k2 in keys2)
            {
                double max = 0;
                string ext2 = Path.GetExtension(k2);
                foreach (var k1 in keys1)
                {
                    if (Path.GetExtension(k1) == ext2)
                    {
                        double sim = CalculateSimilarity(contentCache2[k2], contentCache1[k1]);
                        if (sim > max) max = sim;
                        if (max >= 0.99) break;
                    }
                }
                sumSim2 += max;
            }

            double score1 = sumSim1 / keys1.Count;
            double score2 = sumSim2 / keys2.Count;
            
            result.Score = Math.Max(score1, score2) * 100;
            
            result.LogLines.Add($"\nИТОГ: {result.Score:F1}% схожести");
            result.LogLines.Add($"Средняя схожесть P1 в P2: {(score1 * 100):F1}%");
            result.LogLines.Add($"Средняя схожесть P2 в P1: {(score2 * 100):F1}%");

            return result;
        }

        private static Dictionary<string, string> GetProjectFiles(string rootPath, List<string> ignoredFiles)
        {
            var result = new Dictionary<string, string>();
            try
            {
                var files = Directory.GetFiles(rootPath, "*.*", SearchOption.AllDirectories);
                foreach (var file in files)
                {
                    string ext = Path.GetExtension(file).ToLower();
                    string relativePath = Path.GetRelativePath(rootPath, file);

                    if (ExecutableExtensions.Contains(ext))
                    {
                        // Check if file is in an ignored folder
                        bool ignore = false;
                        foreach (var folder in IgnoredFolders)
                        {
                            if (relativePath.Split(Path.DirectorySeparatorChar).Any(part => string.Equals(part, folder, StringComparison.OrdinalIgnoreCase)))
                            {
                                ignore = true;
                                break;
                            }
                        }

                        if (!ignore)
                        {
                            result[relativePath] = file;
                        }
                        else
                        {
                            ignoredFiles.Add(relativePath);
                        }
                    }
                    else
                    {
                        ignoredFiles.Add(relativePath);
                    }
                }
            }
            catch { }
            return result;
        }

        private static string NormalizeContent(string content)
        {
            // Remove comments
            content = Regex.Replace(content, @"/\*.*?\*/", "", RegexOptions.Singleline);
            content = Regex.Replace(content, @"<!--.*?-->", "", RegexOptions.Singleline);
            content = Regex.Replace(content, @"//.*", "");
            content = Regex.Replace(content, @"#.*", ""); // For python/php
            
            // Remove all whitespace for more robust comparison
            content = Regex.Replace(content, @"\s+", "");
            
            return content.ToLower();
        }

        private static double CalculateSimilarity(string s1, string s2)
        {
            if (s1 == s2) return 1.0;
            if (string.IsNullOrEmpty(s1) || string.IsNullOrEmpty(s2)) return 0;

            // N=3 is generally good for finding small similar blocks
            // Теперь учитываем частоту появления каждой триграммы
            var f1 = GetNGramFrequencies(s1, 3);
            var f2 = GetNGramFrequencies(s2, 3);

            if (f1.Count == 0 || f2.Count == 0) return 0;

            long totalCount1 = Math.Max(1, s1.Length - 2);
            long totalCount2 = Math.Max(1, s2.Length - 2);

            long commonCount = 0;
            foreach (var kvp in f1)
            {
                if (f2.TryGetValue(kvp.Key, out int count2))
                {
                    commonCount += Math.Min(kvp.Value, count2);
                }
            }

            // Коэффициент Сёренсена-Диса для мультимножеств (частот)
            return (2.0 * commonCount) / (totalCount1 + totalCount2);
        }

        private static Dictionary<string, int> GetNGramFrequencies(string text, int n)
        {
            var grams = new Dictionary<string, int>();
            if (string.IsNullOrEmpty(text) || text.Length < n) return grams;

            for (int i = 0; i <= text.Length - n; i++)
            {
                string gram = text.Substring(i, n);
                if (grams.ContainsKey(gram)) grams[gram]++;
                else grams[gram] = 1;
            }
            return grams;
        }
    }
}
