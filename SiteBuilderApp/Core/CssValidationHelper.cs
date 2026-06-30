using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SiteBuilderApp.Core
{
    public enum CssCompareVerdict
    {
        Match,
        DynamicLayout,
        StudentError
    }

    public class CssRuleRecord
    {
        public string Selector { get; set; } = "";
        public string FilePath { get; set; } = "";
        public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Сравнивает computed-стили с декларациями в исходном CSS/HTML,
    /// чтобы отличить ошибку студента от динамической вёрстки (auto, %, flex и т.д.).
    /// </summary>
    public static class CssValidationHelper
    {
        private static readonly Dictionary<string, List<CssRuleRecord>> RulesCache = new(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> LayoutProperties = new(StringComparer.OrdinalIgnoreCase)
        {
            "width", "height", "minwidth", "maxwidth", "minheight", "maxheight",
            "paddingtop", "paddingbottom", "paddingleft", "paddingright",
            "margintop", "marginbottom", "marginleft", "marginright",
            "top", "left", "right", "bottom", "gap", "rowgap", "columngap",
            "flex", "flexbasis", "flexgrow", "flexshrink",
            "fontsize", "lineheight", "transform", "translate",
            "bordertopwidth", "borderbottomwidth", "borderleftwidth", "borderrightwidth",
            "borderradius"
        };

        private static readonly Regex RuleRegex = new(
            @"(?<selector>[^{]+?)\s*{\s*(?<content>[^}]+)\s*}",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex PropertyRegex = new(
            @"(?<property>[^:]+):\s*(?<value>[^;}]+);?",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex InlineStyleRegex = new(
            @"style\s*=\s*[""'](?<style>[^""']+)[""']",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsLayoutProperty(string propertyName)
        {
            if (string.IsNullOrWhiteSpace(propertyName)) return false;
            string norm = NormalizePropertyName(propertyName);
            return LayoutProperties.Contains(norm);
        }

        public static string NormalizePropertyName(string propertyName)
        {
            return propertyName.Replace("-", "").Trim().ToLowerInvariant();
        }

        public static bool IsRelativeOrAutoValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return true;
            string v = value.Trim().ToLowerInvariant();
            if (v is "auto" or "inherit" or "initial" or "unset" or "revert" or "none" or "normal") return true;
            if (v.Contains('%')) return true;
            if (v is "fit-content" or "max-content" or "min-content" or "stretch") return true;
            if (v.StartsWith("calc(") || v.StartsWith("clamp(") || v.StartsWith("min(") || v.StartsWith("max(")) return true;
            if (v.StartsWith("var(")) return true;
            if (Regex.IsMatch(v, @"^\d+(\.\d+)?(fr|em|rem|vh|vw|vmin|vmax|ch|ex)$")) return true;
            return false;
        }

        public static List<CssRuleRecord> GetProjectCssRules(string? projectPath)
        {
            if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
                return new List<CssRuleRecord>();

            if (RulesCache.TryGetValue(projectPath, out var cached))
                return cached;

            var rules = new List<CssRuleRecord>();
            foreach (var file in Directory.GetFiles(projectPath, "*.css", SearchOption.AllDirectories))
            {
                try { rules.AddRange(ParseCssFile(file)); }
                catch { /* skip broken files */ }
            }

            RulesCache[projectPath] = rules;
            return rules;
        }

        public static void InvalidateCache(string? projectPath = null)
        {
            if (projectPath == null) RulesCache.Clear();
            else RulesCache.Remove(projectPath);
        }

        public static string? ExtractIdFromSelector(string? selector)
        {
            if (string.IsNullOrWhiteSpace(selector)) return null;
            var m = Regex.Match(selector, @"#([\w-]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        public static string? GetDeclaredValue(
            List<CssRuleRecord> rules,
            string tag,
            string? id,
            string? classes,
            string propertyName,
            string? inlineDefinedValue = null)
        {
            if (!string.IsNullOrWhiteSpace(inlineDefinedValue))
                return inlineDefinedValue.Trim();

            string normProp = NormalizePropertyName(propertyName);
            string? fromHtml = GetInlineStyleFromMarkup(rules, tag, id, classes, normProp);
            if (!string.IsNullOrWhiteSpace(fromHtml))
                return fromHtml;

            var matching = FindMatchingRules(rules, tag, id, classes);
            for (int i = matching.Count - 1; i >= 0; i--)
            {
                if (matching[i].Properties.TryGetValue(normProp, out var val) && !string.IsNullOrWhiteSpace(val))
                    return val.Trim();
            }

            return null;
        }

        public static CssCompareVerdict CompareComputedProperty(
            string propertyName,
            string studentComputed,
            string referenceComputed,
            string? studentDeclared,
            string? referenceDeclared,
            float pxTolerance = 1.5f)
        {
            if (ValuesMatch(propertyName, studentComputed, referenceComputed, pxTolerance))
                return CssCompareVerdict.Match;

            if (!IsLayoutProperty(propertyName))
                return CssCompareVerdict.StudentError;

            bool studentRelative = IsRelativeOrAutoValue(studentDeclared);
            bool referenceRelative = IsRelativeOrAutoValue(referenceDeclared);

            // Оба не задают фиксированный px — различие computed от layout/viewport
            if (studentRelative && referenceRelative)
                return CssCompareVerdict.DynamicLayout;

            // В коде одинаковые декларации — computed отличается из-за контента/окна
            if (!string.IsNullOrWhiteSpace(studentDeclared) &&
                !string.IsNullOrWhiteSpace(referenceDeclared) &&
                DeclarationsMatch(propertyName, studentDeclared, referenceDeclared, pxTolerance))
                return CssCompareVerdict.DynamicLayout;

            // Студент не задал свойство, эталон тоже — чистая динамика
            if (string.IsNullOrWhiteSpace(studentDeclared) && string.IsNullOrWhiteSpace(referenceDeclared))
                return CssCompareVerdict.DynamicLayout;

            // Явный px в коде студента не совпадает с эталоном
            if (!string.IsNullOrWhiteSpace(studentDeclared) && !string.IsNullOrWhiteSpace(referenceDeclared))
            {
                if (!DeclarationsMatch(propertyName, studentDeclared, referenceDeclared, pxTolerance))
                    return CssCompareVerdict.StudentError;
                return CssCompareVerdict.DynamicLayout;
            }

            // Только у одной стороны есть явная декларация с px
            if (!string.IsNullOrWhiteSpace(studentDeclared) && !IsRelativeOrAutoValue(studentDeclared))
            {
                if (string.IsNullOrWhiteSpace(referenceDeclared) || IsRelativeOrAutoValue(referenceDeclared))
                {
                    // У студента жёсткий px, у эталона auto/% — проверяем, совпадает ли с эталонным computed
                    if (!ValuesMatch(propertyName, studentDeclared, referenceComputed, pxTolerance))
                        return CssCompareVerdict.StudentError;
                }
            }

            if (!string.IsNullOrWhiteSpace(referenceDeclared) && !IsRelativeOrAutoValue(referenceDeclared))
            {
                if (string.IsNullOrWhiteSpace(studentDeclared) || IsRelativeOrAutoValue(studentDeclared))
                {
                    if (!ValuesMatch(propertyName, studentComputed, referenceDeclared, pxTolerance))
                        return CssCompareVerdict.StudentError;
                }
            }

            return CssCompareVerdict.DynamicLayout;
        }

        public static CssCompareVerdict CompareBoundingSize(
            string dimension,
            string studentSize,
            string referenceSize,
            List<CssRuleRecord> studentRules,
            List<CssRuleRecord> referenceRules,
            string tag,
            string? id,
            string? classes,
            string? studentInlineWidth,
            string? studentInlineHeight,
            string? referenceInlineWidth,
            string? referenceInlineHeight,
            float pxTolerance = 2f)
        {
            if (ValuesMatch(dimension, studentSize, referenceSize, pxTolerance))
                return CssCompareVerdict.Match;

            string cssProp = dimension.Equals("height", StringComparison.OrdinalIgnoreCase) ? "height" : "width";
            string? sDecl = GetDeclaredValue(studentRules, tag, id, classes, cssProp,
                dimension.Equals("width", StringComparison.OrdinalIgnoreCase) ? studentInlineWidth : studentInlineHeight);
            string? tDecl = GetDeclaredValue(referenceRules, tag, id, classes, cssProp,
                dimension.Equals("width", StringComparison.OrdinalIgnoreCase) ? referenceInlineWidth : referenceInlineHeight);

            return CompareComputedProperty(cssProp, studentSize, referenceSize, sDecl, tDecl, pxTolerance);
        }

        public static bool ValuesMatch(string propertyName, string? a, string? b, float pxTolerance = 1.5f)
        {
            if (string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b)) return true;
            if (a == null || b == null) return false;

            string va = a.Trim();
            string vb = b.Trim();
            if (va.Equals(vb, StringComparison.OrdinalIgnoreCase)) return true;

            string norm = NormalizePropertyName(propertyName);
            if (norm.Contains("color"))
                return va.Replace(" ", "").Equals(vb.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

            if (IsNumericProperty(norm))
            {
                float fa = ParsePx(va);
                float fb = ParsePx(vb);
                if (fa > 0 || fb > 0)
                    return Math.Abs(fa - fb) <= pxTolerance;
            }

            return false;
        }

        private static bool DeclarationsMatch(string propertyName, string a, string b, float pxTolerance)
        {
            return ValuesMatch(propertyName, a, b, pxTolerance);
        }

        private static bool IsNumericProperty(string normProp)
        {
            return normProp.Contains("width") || normProp.Contains("height") ||
                   normProp.Contains("padding") || normProp.Contains("margin") ||
                   normProp.Contains("size") || normProp.Contains("gap") ||
                   normProp.Contains("top") || normProp.Contains("left") ||
                   normProp.Contains("right") || normProp.Contains("bottom") ||
                   normProp == "lineheight" || normProp.Contains("radius") ||
                   normProp.Contains("border") && normProp.Contains("width");
        }

        public static float ParsePx(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            string val = Regex.Replace(value.Trim(), @"[^\d.,-]", "").Replace(",", ".");
            return float.TryParse(val, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out float res) ? res : 0;
        }

        private static List<CssRuleRecord> ParseCssFile(string filePath)
        {
            var rules = new List<CssRuleRecord>();
            if (!File.Exists(filePath)) return rules;

            string cssContent = File.ReadAllText(filePath);
            foreach (Match match in RuleRegex.Matches(cssContent))
            {
                string selector = match.Groups["selector"].Value.Trim().Replace(Environment.NewLine, " ");
                string content = match.Groups["content"].Value.Trim();

                var rule = new CssRuleRecord
                {
                    Selector = selector,
                    FilePath = filePath,
                    Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                };

                foreach (Match propMatch in PropertyRegex.Matches(content))
                {
                    string propName = NormalizePropertyName(propMatch.Groups["property"].Value);
                    string propValue = propMatch.Groups["value"].Value.Trim();
                    if (!string.IsNullOrEmpty(propName) && !string.IsNullOrEmpty(propValue))
                        rule.Properties[propName] = propValue;
                }

                if (rule.Properties.Count > 0)
                    rules.Add(rule);
            }

            return rules;
        }

        private static List<CssRuleRecord> FindMatchingRules(List<CssRuleRecord> allRules, string tag, string? id, string? classes)
        {
            if (string.IsNullOrEmpty(tag)) return new List<CssRuleRecord>();

            tag = tag.ToLowerInvariant();
            id = (id ?? "").Trim().ToLowerInvariant();
            var classList = (classes ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(c => c.Trim().ToLowerInvariant())
                .Where(c => !string.IsNullOrEmpty(c))
                .ToHashSet();

            bool hasIdOrClasses = !string.IsNullOrEmpty(id) || classList.Any();
            var matching = new List<CssRuleRecord>();

            foreach (var rule in allRules)
            {
                string normalizedSelector = rule.Selector.ToLowerInvariant();
                var parts = normalizedSelector.Split(',', StringSplitOptions.RemoveEmptyEntries);
                bool ruleMatches = false;

                foreach (var part in parts)
                {
                    string cleanPart = part.Trim();
                    if (string.IsNullOrEmpty(cleanPart)) continue;

                    bool partMatches = false;

                    if (!string.IsNullOrEmpty(id) && cleanPart.Contains($"#{id}"))
                        partMatches = true;

                    if (!partMatches)
                    {
                        foreach (var cls in classList)
                        {
                            if (cleanPart.Contains($".{cls}")) { partMatches = true; break; }
                        }
                    }

                    if (!partMatches)
                    {
                        if (cleanPart == "*" || cleanPart == tag)
                        {
                            if (hasIdOrClasses)
                                partMatches = tag is "body" or "html";
                            else
                                partMatches = true;
                        }
                        else if (cleanPart.StartsWith(tag) && (cleanPart.Contains('.') || cleanPart.Contains('#')))
                        {
                            partMatches = true;
                        }
                    }

                    if (partMatches) { ruleMatches = true; break; }
                }

                if (ruleMatches) matching.Add(rule);
            }

            return matching;
        }

        private static string? GetInlineStyleFromMarkup(List<CssRuleRecord> rules, string tag, string? id, string? classes, string normProp)
        {
            // Ищем inline style в HTML/PHP рядом с id или class (упрощённо по файлам проекта)
            var projectDirs = rules.Select(r => Path.GetDirectoryName(r.FilePath)).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in projectDirs)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string root = FindProjectRoot(dir);
                if (string.IsNullOrEmpty(root)) continue;

                foreach (var htmlFile in Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                             .Where(f => f.EndsWith(".php", StringComparison.OrdinalIgnoreCase) ||
                                         f.EndsWith(".html", StringComparison.OrdinalIgnoreCase)))
                {
                    try
                    {
                        string content = File.ReadAllText(htmlFile);
                        if (!string.IsNullOrEmpty(id) && content.Contains($"id=\"{id}\"", StringComparison.OrdinalIgnoreCase))
                        {
                            var val = ExtractInlineProperty(content, id, null, normProp);
                            if (val != null) return val;
                        }

                        foreach (var cls in (classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (content.Contains($"class=\"{cls}\"", StringComparison.OrdinalIgnoreCase) ||
                                content.Contains($"class='{cls}'", StringComparison.OrdinalIgnoreCase))
                            {
                                var val = ExtractInlineProperty(content, null, cls, normProp);
                                if (val != null) return val;
                            }
                        }
                    }
                    catch { /* skip */ }
                }
            }

            return null;
        }

        private static string? ExtractInlineProperty(string html, string? id, string? className, string normProp)
        {
            string pattern = id != null
                ? $@"<[^>]+id\s*=\s*[""']{Regex.Escape(id)}[""'][^>]*>"
                : $@"<[^>]+class\s*=\s*[""'][^""']*\b{Regex.Escape(className ?? "")}\b[^""']*[""'][^>]*>";

            var tagMatch = Regex.Match(html, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!tagMatch.Success) return null;

            var styleMatch = InlineStyleRegex.Match(tagMatch.Value);
            if (!styleMatch.Success) return null;

            foreach (var part in styleMatch.Groups["style"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split(':', 2);
                if (kv.Length == 2 && NormalizePropertyName(kv[0]) == normProp)
                    return kv[1].Trim();
            }

            return null;
        }

        private static string? FindProjectRoot(string startDir)
        {
            var dir = new DirectoryInfo(startDir);
            while (dir != null)
            {
                if (Directory.GetFiles(dir.FullName, "index.php").Any() ||
                    Directory.GetFiles(dir.FullName, "*.css").Any())
                    return dir.FullName;
                dir = dir.Parent;
            }
            return startDir;
        }
    }
}
