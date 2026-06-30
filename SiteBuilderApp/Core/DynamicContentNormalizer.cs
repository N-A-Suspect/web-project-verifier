using System;
using System.Text.RegularExpressions;

namespace SiteBuilderApp.Core
{
    /// <summary>
    /// Нормализует динамический контент (БД, таймеры, даты, ID) для честного сравнения
    /// одинаковых сайтов на двух независимых PHP-серверах.
    /// </summary>
    public static class DynamicContentNormalizer
    {
        public static string NormalizeText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";

            string n = text.Trim();
            n = Regex.Replace(n, @"\s+", " ");
            n = Regex.Replace(n, @"\b\d{1,2}:\d{2}:\d{2}(?:\.\d+)?\b", "{TIME}");
            n = Regex.Replace(n, @"\b\d{4}-\d{2}-\d{2}(?:[ T]\d{2}:\d{2}:\d{2})?\b", "{DATETIME}");
            n = Regex.Replace(n, @"\b\d{2}\.\d{2}\.\d{4}(?:\s+\d{1,2}:\d{2})?\b", "{DATETIME}");
            n = Regex.Replace(n, @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", "{UUID}");
            n = Regex.Replace(n, @"\b\d+\b", "{N}");
            return n;
        }

        public static string NormalizeHtml(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return "";

            string n = html;
            // Атрибуты отладки IDE (абсолютные пути к файлам) ломают сравнение двух PHP-серверов
            n = Regex.Replace(n, @"\s*data-file=""[^""]*""", "", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"\s*data-line=""[^""]*""", "", RegexOptions.IgnoreCase);
            // Абсолютные пути Windows/Linux в тексте и атрибутах
            n = Regex.Replace(n, @"[A-Za-z]:\\[^""'\s<>]*", "{PATH}", RegexOptions.IgnoreCase);
            n = Regex.Replace(n, @"(?:/[\w.-]+)+/[^""'\s<>]*\.php", "{PATH}", RegexOptions.IgnoreCase);
            // Убираем комментарии и лишние пробелы
            n = Regex.Replace(n, @"<!--.*?-->", "", RegexOptions.Singleline);
            n = Regex.Replace(n, @"\s+", " ");
            // Нормализуем динамические фрагменты внутри HTML
            n = Regex.Replace(n, @"\b\d{1,2}:\d{2}:\d{2}(?:\.\d+)?\b", "{TIME}");
            n = Regex.Replace(n, @"\b\d{4}-\d{2}-\d{2}(?:[ T]\d{2}:\d{2}:\d{2})?\b", "{DATETIME}");
            n = Regex.Replace(n, @"\b\d{2}\.\d{2}\.\d{4}(?:\s+\d{1,2}:\d{2})?\b", "{DATETIME}");
            n = Regex.Replace(n, @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", "{UUID}");
            n = Regex.Replace(n, @">\s*\d+\s*<", ">{N}<");
            n = Regex.Replace(n, @"\b\d+\b", "{N}");
            return n.Trim();
        }

        public static bool TextsEquivalent(string? a, string? b)
        {
            return NormalizeText(a) == NormalizeText(b);
        }

        public static bool HtmlEquivalent(string? a, string? b)
        {
            string na = NormalizeHtml(a);
            string nb = NormalizeHtml(b);
            if (na == nb) return true;

            // Допуск: отличие только в пробелах/переносах
            na = Regex.Replace(na, @"\s+", "");
            nb = Regex.Replace(nb, @"\s+", "");
            return na == nb;
        }

        public static bool IsBrokenOrPlaceholderHref(string? href)
        {
            if (string.IsNullOrWhiteSpace(href)) return true;
            href = href.Trim();
            if (href is "#" or "?" or "about:blank") return true;
            if (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) return true;
            if (href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) return true;
            if (href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase)) return true;
            if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return true;
            if (href.Equals("void(0)", StringComparison.OrdinalIgnoreCase)) return true;
            if (href.Equals("#!", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string BuildStructuralFingerprint(string tag, string id, string classes, string href, string name, string type, string? text)
        {
            string cls = string.Join(".",
                (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
            string normText = NormalizeText(text);
            // Текст включаем уже нормализованный — одинаковые шаблоны из БД совпадут
            return $"{tag}|{id}|{cls}|{href}|{name}|{type}|{normText}";
        }
    }

}
