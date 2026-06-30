using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using HtmlAgilityPack;

namespace SiteBuilderApp.Core
{
    public class SiteCrawler
    {
        private readonly string _baseUrl;
        private readonly int _maxPages;
        private readonly HashSet<string> _visitedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };

        /// <summary>
        /// Сводит / и /index.php к одному URL, чтобы страница не проверялась дважды.
        /// </summary>
        public static string NormalizePageUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return url;

            string path = uri.AbsolutePath;
            if (path.EndsWith("/index.php", StringComparison.OrdinalIgnoreCase))
            {
                path = path.Substring(0, path.Length - "index.php".Length);
                if (string.IsNullOrEmpty(path))
                    path = "/";
            }

            var builder = new UriBuilder(uri.Scheme, uri.Host, uri.Port, path);
            return builder.Uri.GetLeftPart(UriPartial.Path);
        }

        public SiteCrawler(string baseUrl, int maxPages = 80)
        {
            _baseUrl = baseUrl.EndsWith("/") ? baseUrl : baseUrl + "/";
            _maxPages = maxPages;
        }

        public async Task<List<string>> CrawlAsync()
        {
            _visitedUrls.Clear();
            var queue = new Queue<string>();
            var queuedUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            queue.Enqueue(_baseUrl);
            queuedUrls.Add(_baseUrl);

            try
            {
                while (queue.Count > 0 && _visitedUrls.Count < _maxPages)
                {
                    var url = queue.Dequeue();

                    var normalizedUrl = NormalizePageUrl(url);

                    if (_visitedUrls.Contains(normalizedUrl))
                        continue;

                    if (!normalizedUrl.StartsWith(NormalizePageUrl(_baseUrl), StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        // Сначала добавляем URL в список посещенных, чтобы он попал в результаты проверки,
                        // даже если страница вернет ошибку (например, 500 Internal Server Error).
                        _visitedUrls.Add(normalizedUrl);

                        var response = await _httpClient.GetAsync(normalizedUrl);
                        if (!response.IsSuccessStatusCode)
                            continue;

                        var contentType = response.Content.Headers.ContentType?.MediaType;
                        if (contentType != "text/html" && contentType != "application/xhtml+xml")
                            continue;

                        var html = await response.Content.ReadAsStringAsync();
                        var doc = new HtmlDocument();
                        doc.LoadHtml(html);

                        var links = doc.DocumentNode.SelectNodes("//a[@href]");
                        if (links == null)
                            continue;

                        foreach (var link in links)
                        {
                            var href = link.GetAttributeValue("href", string.Empty);
                            if (DynamicContentNormalizer.IsBrokenOrPlaceholderHref(href))
                                continue;

                            if (Uri.TryCreate(new Uri(normalizedUrl), href, out var absoluteUri))
                            {
                                var absoluteUrl = NormalizePageUrl(absoluteUri.GetLeftPart(UriPartial.Path));
                                if (!absoluteUrl.StartsWith(NormalizePageUrl(_baseUrl), StringComparison.OrdinalIgnoreCase))
                                    continue;

                                if (queuedUrls.Contains(absoluteUrl))
                                    continue;

                                queue.Enqueue(absoluteUrl);
                                queuedUrls.Add(absoluteUrl);
                            }
                        }
                    }
                    catch (Exception)
                    {
                        // Skip failed pages
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception($"Ошибка при сканировании сайта: {ex.Message}");
            }

            return _visitedUrls.OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
