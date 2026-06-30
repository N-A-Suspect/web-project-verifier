using Microsoft.Web.WebView2.Core;
using SiteBuilderApp.Core;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SiteBuilderApp
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public class ValidationLogEntry
    {
        public string Timestamp { get; set; }
        public string Message { get; set; }
        public Brush Color { get; set; }
        public string Details { get; set; }
        public bool IsError => Message.Contains("❌");
        public bool IsSuccess => Message.Contains("✅") || Message.Contains("🎉");
        public bool IsWarning => Message.Contains("⚠️") || Message.Contains("ℹ️") || Message.Contains("📄") || Message.Contains("===");
    }

    public partial class MainWindow : Window
    {
        private string currentProjectPath;
        private readonly ProjectManager _projectManager = new ProjectManager();
        private PhpServerManager _phpServer = new PhpServerManager();
        private PhpServerManager _adminerServer = new PhpServerManager();
        private MySqlServerManager _mySqlServer = new MySqlServerManager();
        private string _phpPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"Php\php.exe");
        private string _mysqlBinPath = @"MariaDB\bin";
        private string _mysqlDataPath = @"MariaDB\data";

        private string clipboardPath;
        private bool isCutOperation;

        private Stack<Action> undoStack = new Stack<Action>();
        private Stack<Action> redoStack = new Stack<Action>();

        private bool inspectorEnabled = false;

        private string currentTargetFile; // Файл, который редактируется (для ApplyInspectorMarkers)
        private int currentTargetLine;   // Строка в файле, которую нужно модифицировать
        private string currentTargetTag; // Для дополнительной проверки
        private PhpServerManager _taskServer = new PhpServerManager(); // Сервер для эталона
        private string _tempTaskPath;
        private TaskModel _currentTask;
        private ValidationReport _currentReport;
        private StringBuilder _detailedLog = new StringBuilder();
        private string _currentValidatingPage = "";

        private double _virtualWidth = 1920;
        private double _virtualHeight = 1080;


        public MainWindow()
        {
            InitializeComponent();
            CheckDatabaseConnection();
            InitializeWebView();
            UpdateSessionDisplay();

            this.PreviewKeyDown += MainWindow_PreviewKeyDown;
            this.SizeChanged += (s, e) => UpdateTaskAspectRatio();
            TaskHostGrid.SizeChanged += (s, e) => UpdateTaskAspectRatio();
        }

        private void CheckDatabaseConnection()
        {
            var settings = SettingsManager.Load();
            if (settings.UsePostgre)
            {
                var db = OrganizationRepository.GetDatabase(settings);
                if (db.ConnectionFailed)
                {
                    MessageBox.Show(
                        "Не удалось подключиться к базе данных PostgreSQL.\n\n" +
                        "Проверьте настройки подключения (IP-адрес, логин, пароль) в разделе 'Настройки' и перезапустите приложение.\n\n" +
                        "Приложение продолжит работу, но функции синхронизации и хранения данных будут недоступны.",
                        "Ошибка подключения к БД",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }

        private void UpdateSessionDisplay()
        {
            SessionUserText.Text = UserSession.DisplayName;
            if (SubmissionsBtn != null)
                SubmissionsBtn.Visibility = UserSession.IsTeacher ? Visibility.Visible : Visibility.Collapsed;
            if (HistoryBtn != null)
                HistoryBtn.Visibility = UserSession.IsStudent ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Logout_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Выйти из аккаунта и вернуться на экран входа?", "Выход",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            UserSession.RequestLogout();
            Close();
        }

        public class ElementAttribute
        {
            public string Name { get; set; }
            public string Value { get; set; }
        }

        public class CssRule
        {
            public string Selector { get; set; }
            public string FilePath { get; set; }       // Локальный путь к CSS-файлу
            public int StartLine { get; set; }         // Строка начала правила в файле (для открытия и редактирования)
            public int StartOffset { get; set; }       // Смещение (индекс) начала правила в тексте
            public int Length { get; set; }            // Длина текста правила
            public Dictionary<string, string> Properties { get; set; } = new Dictionary<string, string>(); // Свойства:значения
            public string FullText { get; set; }       // Полный текст правила, как оно есть в файле
        }

        private const int ComparisonViewportWidth = 1280;
        private const int ComparisonViewportHeight = 800;

        private async Task ApplyComparisonViewportAsync(CoreWebView2 wv1, CoreWebView2 wv2)
        {
            string metrics = JsonSerializer.Serialize(new
            {
                width = ComparisonViewportWidth,
                height = ComparisonViewportHeight,
                deviceScaleFactor = 1,
                mobile = false
            });
            await Task.WhenAll(
                wv1.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", metrics),
                wv2.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", metrics)
            );
        }

        private async Task ClearComparisonViewportAsync(CoreWebView2 wv1, CoreWebView2 wv2)
        {
            await Task.WhenAll(
                wv1.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}"),
                wv2.CallDevToolsProtocolMethodAsync("Emulation.clearDeviceMetricsOverride", "{}")
            );
        }

        private static string GetElementFingerprint(ElementData e)
        {
            if (!string.IsNullOrWhiteSpace(e.Fingerprint))
                return e.Fingerprint;

            string id = CssValidationHelper.ExtractIdFromSelector(e.Selector) ?? "";
            string cls = string.Join(".",
                (e.Classes ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).OrderBy(c => c));
            return DynamicContentNormalizer.BuildStructuralFingerprint(e.Tag, id, cls, "", "", "", e.Text);
        }

        private static bool InteractiveElementsMatch(InteractiveElement a, InteractiveElement b)
        {
            if (a == null || b == null) return false;
            if (!string.IsNullOrEmpty(a.Id) && a.Id == b.Id) return true;
            if (!string.IsNullOrEmpty(a.Name) && a.Name == b.Name && a.Tag == b.Tag && a.Type == b.Type) return true;
            return a.Tag == b.Tag && a.Type == b.Type &&
                   DynamicContentNormalizer.TextsEquivalent(a.Text, b.Text) &&
                   (string.IsNullOrEmpty(a.Href) || a.Href == b.Href);
        }

        const string StabilizePageScript = @"
(function() {
    const id = '__val_freeze_styles__';
    if (!document.getElementById(id)) {
        const s = document.createElement('style');
        s.id = id;
        s.textContent = '*,*::before,*::after{animation:none!important;animation-duration:0s!important;transition:none!important;transition-duration:0s!important;scroll-behavior:auto!important;}';
        (document.head || document.documentElement).appendChild(s);
    }
    try { window.scrollTo(0, 0); } catch(e) {}
    try { document.documentElement.scrollTop = 0; if (document.body) document.body.scrollTop = 0; } catch(e) {}
    try { document.getAnimations().forEach(a => { try { a.cancel(); } catch(e) { try { a.pause(); } catch(e2){} } }); } catch(e) {}
    try { document.querySelectorAll('video,audio,marquee').forEach(el => { try { el.pause && el.pause(); } catch(e) {} }); } catch(e) {}
    return true;
})()";

        const string ScanScript = @"
(function() {
    function normalizeText(text) {
        let n = (text || '').trim().substring(0, 50).replace(/\s+/g, ' ');
        n = n.replace(/\b\d{1,2}:\d{2}:\d{2}(\.\d+)?\b/g, '{TIME}');
        n = n.replace(/\b\d{4}-\d{2}-\d{2}(?:[ T]\d{2}:\d{2}:\d{2})?\b/g, '{DATETIME}');
        n = n.replace(/\b\d{2}\.\d{2}\.\d{4}(?:\s+\d{1,2}:\d{2})?\b/g, '{DATETIME}');
        n = n.replace(/\b[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\b/gi, '{UUID}');
        n = n.replace(/\b\d+\b/g, '{N}');
        return n;
    }

    function getSelector(el) {
        if (el.id) return '#' + el.id;
        let path = el.tagName;
        if (el.className && typeof el.className === 'string') {
            const cls = el.className.split(/\s+/).filter(c => c).sort().join('.');
            if (cls) path += '.' + cls;
        }
        let parent = el.parentElement;
        if (parent) {
            let index = Array.from(parent.children).indexOf(el) + 1;
            path += ':nth-child(' + index + ')';
        }
        while (parent && parent !== document.body && parent.parentElement) {
            let pTag = parent.tagName;
            let pIndex = Array.from(parent.parentElement.children).indexOf(parent) + 1;
            path = pTag + ':nth-child(' + pIndex + ') > ' + path;
            parent = parent.parentElement;
        }
        return path;
    }

    function getFingerprint(el) {
        const id = el.id || '';
        const cls = (typeof el.className === 'string')
            ? el.className.split(/\s+/).filter(Boolean).sort().join('.') : '';
        const text = normalizeText(el.innerText || el.value || '');
        const href = el.tagName === 'A' ? (el.getAttribute('href') || '') : '';
        const name = el.getAttribute('name') || '';
        const type = el.getAttribute('type') || '';
        return el.tagName + '|' + id + '|' + cls + '|' + href + '|' + name + '|' + type + '|' + text;
    }

    function getDefinedStyles(el) {
        const styles = {};
        try {
            const sheets = document.styleSheets;
            for (let i = 0; i < sheets.length; i++) {
                try {
                    const rules = sheets[i].cssRules || sheets[i].rules;
                    if (!rules) continue;
                    for (let j = 0; j < rules.length; j++) {
                        if (rules[j].selectorText && el.matches(rules[j].selectorText)) {
                            const s = rules[j].style;
                            for (let k = 0; k < s.length; k++) {
                                const name = s[k];
                                styles[name] = s.getPropertyValue(name);
                            }
                        }
                    }
                } catch (e) {}
            }
            if (el.style) {
                for (let k = 0; k < el.style.length; k++) {
                    const name = el.style[k];
                    styles[name] = el.style.getPropertyValue(name);
                }
            }
        } catch (e) {}
        return styles;
    }

    try {
        const nodes = document.querySelectorAll('h1, h2, h3, h4, h5, h6, p, a, button, li, span, div, section, form, header, footer, nav, table, thead, tbody, tr, td, th, img, .btn, .item');
        return JSON.stringify(Array.from(nodes).map(el => {
            const s = window.getComputedStyle(el);
            const r = el.getBoundingClientRect();
            const defined = getDefinedStyles(el);
            
            const interestingStyles = [
                'color', 'backgroundColor', 'fontSize', 'fontWeight', 'fontStyle', 'textAlign', 
                'display', 'visibility', 'opacity', 'borderRadius', 
                'width', 'height', 'minWidth', 'maxWidth', 'minHeight', 'maxHeight',
                'paddingTop', 'paddingBottom', 'paddingLeft', 'paddingRight',
                'marginTop', 'marginBottom', 'marginLeft', 'marginRight',
                'borderTopWidth', 'borderTopStyle', 'borderTopColor',
                'borderBottomWidth', 'borderBottomStyle', 'borderBottomColor',
                'flexGrow', 'flexDirection', 'justifyContent', 'alignItems', 'gap',
                'position', 'top', 'left', 'bottom', 'right', 'zIndex', 'boxShadow', 'textDecoration',
                'listStyleType', 'textTransform', 'lineHeight'
            ];
            const stylesDict = {};
            const definedDict = {};
            const kebab = p => p.replace(/[A-Z]/g, m => '-' + m.toLowerCase());

            interestingStyles.forEach(prop => {
                stylesDict[prop] = s[prop];
                const k = kebab(prop);
                if (defined[k]) definedDict[prop] = defined[k];
                else if (defined[prop]) definedDict[prop] = defined[prop];
            });

            return {
                Tag: el.tagName,
                Text: (el.innerText || '').trim().substring(0, 50),
                Width: Math.round(r.width) + 'px',
                Height: Math.round(r.height) + 'px',
                Classes: el.className,
                Html: el.innerHTML.substring(0, 100),
                Selector: getSelector(el),
                Fingerprint: getFingerprint(el),
                Styles: stylesDict,
                DefinedStyles: definedDict
            };
        }));
    } catch (e) { return JSON.stringify([{ Tag: 'ERROR', Text: e.message }]); }
})();";

        const string FillInputsScript = @"
(function() {
    const inputs = document.querySelectorAll('input[type=""text""], input[type=""email""], input[type=""password""], input[type=""number""], textarea, select');
    inputs.forEach(el => {
        // Устанавливаем значение, если оно пустое ИЛИ если это стандартное тестовое значение (для синхронизации)
        if (!el.value || el.value.trim() === '' || el.value === 'TEST_VALUE' || el.value === 'Test_value') {
            if (el.tagName === 'SELECT') {
                if (el.options.length > 1) el.selectedIndex = 1;
            } else {
                let type = el.getAttribute('type') || 'text';
                if (type === 'email') el.value = 'test@example.com';
                else if (type === 'number') el.value = '123';
                else if (type === 'password') el.value = 'Pas12345';
                else if (type === 'date') el.value = '2024-01-01';
                else el.value = 'Тестовый текст';
            }
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
            el.dispatchEvent(new Event('blur', { bubbles: true }));
        }
    });
    return true;
})()";

        const string GetInteractablesScript = @"
(function() {
    const interactives = Array.from(document.querySelectorAll('button, a, input, [role=""button""], [onclick], label, select'));
    
    // Добавляем все элементы, у которых есть стиль pointer, или которые явно кликабельны
    const all = document.querySelectorAll('*');
    all.forEach(el => {
        const s = window.getComputedStyle(el);
        if ((s.cursor === 'pointer' || el.onclick || el.getAttribute('onclick')) && !interactives.includes(el)) {
            // Проверяем, не слишком ли большой элемент (чтобы не кликать по всему фону)
            const rect = el.getBoundingClientRect();
            if (rect.width > 0 && rect.height > 0 && rect.width < 500) {
                interactives.push(el);
            }
        }
    });

    return JSON.stringify(interactives.map((el, index) => {
        el.setAttribute('data-v-id', index);
        let href = el.tagName === 'A' ? el.getAttribute('href') || '' : '';
        let parent = el.parentElement;
        let parentInfo = parent ? (parent.tagName + (parent.className ? '.' + parent.className : '')) : '';
        return {
            vid: index,
            tag: el.tagName,
            type: el.type || '',
            name: el.name || '',
            text: (el.innerText || el.value || '').trim().substring(0, 30),
            id: el.id,
            classes: el.className,
            href: href,
            parentInfo: parentInfo
        };
    }));
})()";

        const string BehaviorSnapshotScript = @"
(function() {
    function normalizeText(text) {
        let n = (text || '').trim().substring(0, 50).replace(/\s+/g, ' ');
        n = n.replace(/\b\d{1,2}:\d{2}:\d{2}(\.\d+)?\b/g, '{TIME}');
        n = n.replace(/\b\d{4}-\d{2}-\d{2}(?:[ T]\d{2}:\d{2}:\d{2})?\b/g, '{DATETIME}');
        n = n.replace(/\b\d{2}\.\d{2}\.\d{4}(?:\s+\d{1,2}:\d{2})?\b/g, '{DATETIME}');
        n = n.replace(/\b[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}\b/gi, '{UUID}');
        n = n.replace(/\b\d+\b/g, '{N}');
        return n;
    }
    function getSelector(el) {
        if (el.id) return '#' + el.id;
        let path = el.tagName;
        if (el.className && typeof el.className === 'string') {
            const cls = el.className.split(/\s+/).filter(c => c).sort().join('.');
            if (cls) path += '.' + cls;
        }
        let parent = el.parentElement;
        if (parent) {
            let index = Array.from(parent.children).indexOf(el) + 1;
            path += ':nth-child(' + index + ')';
        }
        while (parent && parent !== document.body && parent.parentElement) {
            let pTag = parent.tagName;
            let pIndex = Array.from(parent.parentElement.children).indexOf(parent) + 1;
            path = pTag + ':nth-child(' + pIndex + ') > ' + path;
            parent = parent.parentElement;
        }
        return path;
    }
    function getFingerprint(el) {
        const id = el.id || '';
        const cls = (typeof el.className === 'string')
            ? el.className.split(/\s+/).filter(Boolean).sort().join('.') : '';
        const text = normalizeText(el.innerText || el.value || '');
        const href = el.tagName === 'A' ? (el.getAttribute('href') || '') : '';
        const name = el.getAttribute('name') || '';
        const type = el.getAttribute('type') || '';
        return el.tagName + '|' + id + '|' + cls + '|' + href + '|' + name + '|' + type + '|' + text;
    }
    const nodes = document.querySelectorAll('button, a, input, select, textarea, label, [role=""button""], h1,h2,h3,h4,p,li,span,div,section,form,table,tr,td,th,img');
    const norm = t => (t || '').trim().substring(0, 50);
    return JSON.stringify(Array.from(nodes).map(el => ({
        Tag: el.tagName,
        Text: norm(el.innerText || el.value),
        Classes: el.className || '',
        Html: (el.innerHTML || '').substring(0, 120),
        Selector: getSelector(el),
        Fingerprint: getFingerprint(el),
        Display: window.getComputedStyle(el).display,
        Visibility: window.getComputedStyle(el).visibility,
        Opacity: window.getComputedStyle(el).opacity
    })));
})()";

        const string TrackActionByKeyScript = @"
(function(keyJson) {
    const key = JSON.parse(keyJson);
    const norm = v => (v || '').trim().substring(0, 30);
    let el = null;
    if (key.id) el = document.getElementById(key.id);
    if (!el) {
        const tag = (key.tag || '').toLowerCase();
        const candidates = Array.from(document.querySelectorAll(tag || '*'));
        el = candidates.find(c => {
            if (key.id && c.id !== key.id) return false;
            if (key.text && norm(c.innerText || c.value) !== norm(key.text)) return false;
            if (key.type && (c.type || '') !== key.type) return false;
            if (key.name && (c.name || '') !== key.name) return false;
            if (key.href && tag === 'a') {
                const h = c.getAttribute('href') || '';
                if (h !== key.href) return false;
            }
            return true;
        });
    }
    if (!el) return false;
    try {
        el.scrollIntoView({ behavior: 'instant', block: 'center' });
        const dispatch = (type, params = {}) => {
            el.dispatchEvent(new MouseEvent(type, { view: window, bubbles: true, cancelable: true, ...params }));
        };
        dispatch('mouseover');
        dispatch('mousedown');
        if (el.focus) el.focus();
        dispatch('mouseup');
        dispatch('click');
        if (el.tagName === 'LABEL' && el.htmlFor) {
            const linked = document.getElementById(el.htmlFor);
            if (linked) linked.click();
        }
        return true;
    } catch(e) { return false; }
})";

        const string WaitForDomStableScript = @"
(function(quietMs, maxMs) {
    return new Promise(resolve => {
        let timer;
        const timeout = setTimeout(() => { try { obs.disconnect(); } catch(e){} resolve(true); }, maxMs);
        const obs = new MutationObserver(() => {
            clearTimeout(timer);
            timer = setTimeout(() => { clearTimeout(timeout); try { obs.disconnect(); } catch(e){} resolve(true); }, quietMs);
        });
        if (document.body) obs.observe(document.body, { childList: true, subtree: true, attributes: true, characterData: true });
        else { clearTimeout(timeout); resolve(true); }
        timer = setTimeout(() => { clearTimeout(timeout); try { obs.disconnect(); } catch(e){} resolve(true); }, quietMs);
    });
})";

        private const int MaxBehaviorInteractions = 30;
        private const int BehaviorQuietMs = 180;
        private const int BehaviorMaxWaitMs = 1800;
        private const int ComparisonQuietMs = 400;
        private const int ComparisonMaxWaitMs = 6000;

        private async Task WaitForComparisonStableAsync(CoreWebView2 wv1, CoreWebView2 wv2)
        {
            string script = $"{WaitForDomStableScript}({ComparisonQuietMs}, {ComparisonMaxWaitMs})";
            await Task.WhenAll(wv1.ExecuteScriptAsync(script), wv2.ExecuteScriptAsync(script));
        }

        private async Task PreparePageForComparisonAsync(CoreWebView2 wv1, CoreWebView2 wv2)
        {
            await ApplyComparisonViewportAsync(wv1, wv2);
            await Task.WhenAll(wv1.ExecuteScriptAsync(FillInputsScript), wv2.ExecuteScriptAsync(FillInputsScript));

            for (int pass = 0; pass < 3; pass++)
            {
                await WaitForComparisonStableAsync(wv1, wv2);
                await Task.WhenAll(wv1.ExecuteScriptAsync(StabilizePageScript), wv2.ExecuteScriptAsync(StabilizePageScript));
            }
            await WaitForComparisonStableAsync(wv1, wv2);
        }

        private async Task StabilizeBothPagesAsync(CoreWebView2 wv1, CoreWebView2 wv2)
        {
            await Task.WhenAll(wv1.ExecuteScriptAsync(StabilizePageScript), wv2.ExecuteScriptAsync(StabilizePageScript));
            await WaitForComparisonStableAsync(wv1, wv2);
        }

        private async Task WaitForDomStableAsync(Microsoft.Web.WebView2.Core.CoreWebView2 wv1, Microsoft.Web.WebView2.Core.CoreWebView2 wv2)
        {
            string script = $"{WaitForDomStableScript}({BehaviorQuietMs}, {BehaviorMaxWaitMs})";
            await Task.WhenAll(
                wv1.ExecuteScriptAsync(script),
                wv2.ExecuteScriptAsync(script)
            );
        }

        private async Task ReloadBehaviorPagesAsync(string studentUrl, string taskUrl)
        {
            webView.CoreWebView2.Navigate(studentUrl);
            webViewTask.CoreWebView2.Navigate(taskUrl);
            await Task.WhenAll(WaitForNavigationAsync(webView.CoreWebView2), WaitForNavigationAsync(webViewTask.CoreWebView2));
            await PreparePageForComparisonAsync(webView.CoreWebView2, webViewTask.CoreWebView2);
        }

        private async Task<List<ElementData>> GetBehaviorSnapshotAsync(Microsoft.Web.WebView2.Wpf.WebView2 browser, Microsoft.Web.WebView2.Wpf.WebView2 otherBrowser)
        {
            await StabilizeBothPagesAsync(browser.CoreWebView2, otherBrowser.CoreWebView2);
            string raw = await browser.CoreWebView2.ExecuteScriptAsync(BehaviorSnapshotScript);
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return SafeDeserializeWebViewResult<List<ElementData>>(raw, options) ?? new List<ElementData>();
        }

        private string BuildInteractionKey(InteractiveElement el)
        {
            return JsonSerializer.Serialize(new
            {
                tag = el.Tag,
                id = el.Id ?? "",
                text = el.Text ?? "",
                type = el.Type ?? "",
                name = el.Name ?? "",
                href = el.Href ?? ""
            });
        }

        private async Task<bool> TrackInteractionAsync(Microsoft.Web.WebView2.Wpf.WebView2 browser, InteractiveElement el)
        {
            string keyJson = BuildInteractionKey(el);
            string escaped = JsonSerializer.Serialize(keyJson);
            string raw = await browser.CoreWebView2.ExecuteScriptAsync($"{TrackActionByKeyScript}({escaped})");
            return raw != null && raw.Trim('"').ToLower() == "true";
        }

        const string TrackActionScript = @"
(function(vid) {
    const el = document.querySelector(`[data-v-id=""${vid}""]`);
    if (!el) return false;
    
    try {
        el.scrollIntoView({ behavior: 'instant', block: 'center' });
        
        const dispatch = (type, params = {}) => {
            const ev = new MouseEvent(type, {
                view: window, bubbles: true, cancelable: true, ...params
            });
            el.dispatchEvent(ev);
        };

        dispatch('mouseover');
        dispatch('mousedown');
        if (el.focus) el.focus();
        dispatch('mouseup');
        dispatch('click');
        
        if (el.tagName === 'LABEL' && el.htmlFor) {
            const linked = document.getElementById(el.htmlFor);
            if (linked) linked.click();
        }
        return true;
    } catch(e) { return false; }
})";

        private Task WaitForNavigationAsync(CoreWebView2 webView)
        {
            var tcs = new TaskCompletionSource<bool>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null;
            handler = (s, e) =>
            {
                webView.NavigationCompleted -= handler;
                tcs.SetResult(true);
            };
            webView.NavigationCompleted += handler;
            return tcs.Task;
        }

        private HashSet<string> _testedInteractions = new HashSet<string>();
        private List<string> _allSiteUrls = new List<string>();

        private async void ValidateCurrentPage_Click(object sender, RoutedEventArgs e)
        {
            if (webView.CoreWebView2 == null || webViewTask.CoreWebView2 == null) return;
            string currentUrl = webView.Source.ToString();
            if (string.IsNullOrEmpty(currentUrl) || !currentUrl.StartsWith("http")) return;

            ErrorList.Items.Clear();
            LogAction("📄 Запуск валидации ТЕКУЩЕЙ страницы...", Brushes.Orange);
            _testedInteractions.Clear();

            try
            {
                var uri = new Uri(currentUrl);
                string baseUrl = uri.GetLeftPart(UriPartial.Authority) + "/";
                string relativePath = new Uri(baseUrl).MakeRelativeUri(uri).ToString();
                if (string.IsNullOrEmpty(relativePath)) relativePath = "index.php";

                // Убеждаемся, что мы знаем все URL для фильтрации ссылок (если еще не сканировали)
                if (_allSiteUrls == null || _allSiteUrls.Count == 0)
                {
                    var crawler = new SiteCrawler(baseUrl);
                    _allSiteUrls = await crawler.CrawlAsync();
                }

                await RunSinglePageValidationAsync(currentUrl, relativePath);
                LogAction("✅ Проверка страницы завершена.", Brushes.DarkGreen);
            }
            catch (Exception ex) { LogAction($"❌ Ошибка: {ex.Message}", Brushes.Red); }
        }

        private HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

        private async Task RunSinglePageValidationAsync(string url, string relativePath)
        {
            string baseUrl = new Uri(url).GetLeftPart(UriPartial.Authority) + "/";
            string taskBaseUrl = $"http://localhost:{_taskServer.Port}/";
            var taskUrl = new Uri(new Uri(taskBaseUrl), relativePath).ToString();

            _detailedLog.AppendLine($"\n>>> СТРАНИЦА: {relativePath} <<<");
            _detailedLog.AppendLine($"URL Студента: {url}");
            _detailedLog.AppendLine($"URL Эталона: {taskUrl}");
            _detailedLog.AppendLine("------------------------------------------------");

            // Clear separator for page
            LogAction("================================================", Brushes.Gray);
            LogAction($"📄 ПРОВЕРКА СТРАНИЦЫ: {relativePath}", Brushes.Blue);
            LogAction("------------------------------------------------", Brushes.Gray);

            webView.CoreWebView2.Navigate(url);
            webViewTask.CoreWebView2.Navigate(taskUrl);
            await Task.WhenAll(WaitForNavigationAsync(webView.CoreWebView2), WaitForNavigationAsync(webViewTask.CoreWebView2));

            await PreparePageForComparisonAsync(webView.CoreWebView2, webViewTask.CoreWebView2);

            try
            {
            // 1. HTML/CSS
            if (_currentTask == null || _currentTask.DomCheckEnabled || _currentTask.CssCheckEnabled)
            {
                LogAction("   🔍 Проверка верстки и структуры...", Brushes.Gray);
                await StabilizeBothPagesAsync(webView.CoreWebView2, webViewTask.CoreWebView2);
                string[] scanResults = await Task.WhenAll(
                    webView.CoreWebView2.ExecuteScriptAsync(ScanScript),
                    webViewTask.CoreWebView2.ExecuteScriptAsync(ScanScript));
                string studentRaw = scanResults[0];
                string taskRaw = scanResults[1];

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var studentData = SafeDeserializeWebViewResult<List<ElementData>>(studentRaw, options);
                var taskData = SafeDeserializeWebViewResult<List<ElementData>>(taskRaw, options);

                if (studentData != null && taskData != null)
                {
                    CompareSites(studentData, taskData);
                }
                else
                {
                    LogAction("   ⚠️ Не удалось получить данные для сравнения верстки.", Brushes.Orange);
                }
            }

            // 2. JS Verification
            if (_currentTask != null && _currentTask.JsCheckEnabled)
            {
                // ПРОВЕРЯЕМ НАЛИЧИЕ КОДА НА ЭТАЛОНЕ
                string checkJsScript = @"(function() { 
                    return document.getElementsByTagName('script').length > 0 || 
                           !!document.querySelector('[onclick],[onmouseover],[onchange],[onsubmit],[onkeydown],[onload]');
                })()";

                string hasJsRaw = await webViewTask.CoreWebView2.ExecuteScriptAsync(checkJsScript);
                bool hasJsInReference = hasJsRaw != null && hasJsRaw.Trim('"').ToLower() == "true";

                if (!hasJsInReference && string.IsNullOrWhiteSpace(_currentTask.JsTests))
                {
                    LogAction("   ℹ️ JS отсутствует в эталоне (пропуск).", Brushes.Gray);
                }
                else
                {
                    LogAction("   🔍 Проверка JavaScript и поведения...", Brushes.Gray);
                    // Custom JS Tests (Run on student page)
                    if (!string.IsNullOrWhiteSpace(_currentTask.JsTests))
                    {
                        string testScript = $"(async function() {{ try {{ {_currentTask.JsTests} }} catch(e) {{ return JSON.stringify(['Ошибка: ' + e.message]); }} }})()";
                        string jsResultRaw = await webView.CoreWebView2.ExecuteScriptAsync(testScript);
                        var jsErrors = SafeDeserializeWebViewResult<List<string>>(jsResultRaw);
                        if (jsErrors != null && jsErrors.Count > 0)
                        {
                            foreach (var err in jsErrors) LogAction($"❌ JS Test: {err}", Brushes.Red);
                        }
                        else
                        {
                            LogAction("✅ JS тесты пройдены.", Brushes.DarkGreen);
                        }
                    }

                    // Auto Behavior Comparison
                    if (_currentTask.JsAutoCompareEnabled)
                    {
                        await CompareBehaviorAsync(relativePath);
                    }
                }
            }
            else if (_currentTask == null)
            {
                await CompareBehaviorAsync(relativePath);
            }

            // 3. PHP Verification
            bool isPhpFile = relativePath.EndsWith(".php", StringComparison.OrdinalIgnoreCase);
            if (_currentTask != null && _currentTask.PhpCheckEnabled)
            {
                if (isPhpFile)
                {
                    LogAction("   🔍 Проверка PHP логики...", Brushes.Gray);
                    await RunPhpValidationAsync(url, taskUrl, relativePath);
                }
                // На не-PHP страницах молчим, чтобы не засорять лог
            }
            else if (_currentTask == null)
            {
                if (isPhpFile) await RunPhpValidationAsync(url, taskUrl, relativePath);
            }
            }
            finally
            {
                await ClearComparisonViewportAsync(webView.CoreWebView2, webViewTask.CoreWebView2);
            }
        }

        private string? GetActiveProjectPath()
        {
            if (!string.IsNullOrWhiteSpace(currentProjectPath))
                return currentProjectPath;
            return _projectManager.CurrentProjectPath;
        }

        private async Task RunPhpValidationAsync(string studentUrl, string taskUrl, string relativePath)
        {
            string? projectPath = GetActiveProjectPath();

            // 3.1 Syntax Check
            if (_currentTask.PhpCheckSyntax && relativePath.EndsWith(".php"))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(projectPath))
                    {
                        LogAction("⚠️ Путь к проекту студента не задан — синтаксис PHP не проверен.", Brushes.Orange);
                    }
                    else if (string.IsNullOrWhiteSpace(_phpPath) || !File.Exists(_phpPath))
                    {
                        LogAction($"⚠️ Не найден php.exe: {_phpPath}", Brushes.Orange);
                    }
                    else
                    {
                    string filePath = Path.Combine(projectPath, relativePath);
                    if (File.Exists(filePath))
                    {
                        var startInfo = new ProcessStartInfo
                        {
                            FileName = _phpPath,
                            Arguments = $"-l \"{filePath}\"",
                            UseShellExecute = false,
                            RedirectStandardOutput = true,
                            CreateNoWindow = true
                        };
                        using (var process = Process.Start(startInfo))
                        {
                            string output = await process.StandardOutput.ReadToEndAsync();
                            if (!output.Contains("No syntax errors detected"))
                            {
                                LogAction($"❌ Ошибка синтаксиса PHP в {relativePath}: {output}", Brushes.Red);
                            }
                            else
                            {
                                LogAction("✅ Синтаксис PHP корректен.", Brushes.DarkGreen);
                            }
                        }
                    }
                    else
                    {
                        LogAction($"⚠️ Файл {relativePath} не найден в проекте.", Brushes.Orange);
                    }
                    }
                }
                catch (Exception ex) { LogAction($"⚠️ Не удалось проверить синтаксис PHP: {ex.Message}", Brushes.Orange); }
            }

            // 3.2 Auto Response Comparison
            if (_currentTask.PhpAutoCompareEnabled)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(_tempTaskPath))
                    {
                        LogAction("⚠️ Эталон не загружен — сравнение PHP вывода пропущено.", Brushes.Orange);
                        return;
                    }

                    // Проверяем, есть ли ВООБЩЕ PHP в эталоне.
                    // Для этого скачиваем исходник из временной папки эталона
                    string refFilePath = Path.Combine(_tempTaskPath, relativePath);
                    bool hasPhpInReference = false;
                    if (File.Exists(refFilePath))
                    {
                        string content = File.ReadAllText(refFilePath);
                        hasPhpInReference = content.Contains("<?php") || content.Contains("<?=");
                    }

                    if (!hasPhpInReference)
                    {
                        LogAction($"   ℹ️ PHP в файле {relativePath} отсутствует (статическая страница).", Brushes.Gray);
                    }
                    else
                    {
                        string studentResp = "";
                        try
                        {
                            var studentMsg = await _httpClient.GetAsync(studentUrl);
                            studentResp = await studentMsg.Content.ReadAsStringAsync();

                            if (!studentMsg.IsSuccessStatusCode)
                            {
                                LogAction($"❌ PHP: Страница '{relativePath}' вернула код ошибки {(int)studentMsg.StatusCode} ({studentMsg.ReasonPhrase})", Brushes.Red);
                            }
                            else if (ContainsPhpErrors(studentResp))
                            {
                                LogAction($"❌ PHP: На странице '{relativePath}' обнаружены ошибки выполнения (Warning/Fatal error/Notice)", Brushes.Red);
                            }
                        }
                        catch (Exception ex)
                        {
                            LogAction($"❌ PHP: Не удалось получить ответ от страницы '{relativePath}': {ex.Message}", Brushes.Red);
                            return;
                        }

                        var taskResp = await _httpClient.GetStringAsync(taskUrl);

                        if (DynamicContentNormalizer.HtmlEquivalent(studentResp, taskResp))
                        {
                            LogAction($"✅ PHP: Вывод '{relativePath}' совпадает с эталоном (с учётом динамики).", Brushes.DarkGreen);
                        }
                        else
                        {
                            string sNorm = DynamicContentNormalizer.NormalizeHtml(studentResp);
                            string tNorm = DynamicContentNormalizer.NormalizeHtml(taskResp);
                            string sShort = sNorm.Length > 30 ? sNorm.Substring(0, 30) + "..." : sNorm;
                            string tShort = tNorm.Length > 30 ? tNorm.Substring(0, 30) + "..." : tNorm;

                            if (_currentTask.PhpStrictComparison)
                            {
                                LogAction($"❌ PHP ({relativePath}): Вывод отличается от эталона.", Brushes.Red, $"Вы получили: '{sShort}', ожидали: '{tShort}'");
                            }
                            else
                            {
                                LogAction($"⚠️ PHP ({relativePath}): Текстовый вывод отличается (допускается настройками).", Brushes.Orange, $"Вы получили: '{sShort}', ожидали: '{tShort}'");
                            }
                        }
                    }
                }
                catch (Exception ex) { LogAction($"⚠️ PHP: Ошибка при обработке {relativePath}: {ex.Message}", Brushes.Orange); }
            }

            // 3.3 Custom PHP Tests
            if (!string.IsNullOrWhiteSpace(_currentTask.PhpTests))
            {
                try
                {
                    string testFileName = "_validation_test_" + Guid.NewGuid().ToString("N") + ".php";
                    if (string.IsNullOrWhiteSpace(projectPath))
                    {
                        LogAction("⚠️ Путь к проекту студента не задан — PHP-тесты не выполнены.", Brushes.Orange);
                        return;
                    }

                    string testFilePath = Path.Combine(projectPath, testFileName);

                    // Шаблон для тестов: оборачиваем код и выводим результат в JSON
                    string wrapper = "<?php\nheader('Content-Type: application/json');\n$errors = [];\ntry {\n" +
                                     _currentTask.PhpTests +
                                     "\n} catch(Exception $e) { $errors[] = 'PHP Exception: ' . $e->getMessage(); }\n" +
                                     "echo json_encode($errors);\n?>";

                    File.WriteAllText(testFilePath, wrapper);

                    string testUrl = studentUrl.Substring(0, studentUrl.LastIndexOf('/') + 1) + testFileName;
                    var resultRaw = await _httpClient.GetStringAsync(testUrl);

                    var errors = JsonSerializer.Deserialize<List<string>>(resultRaw);
                    if (errors != null && errors.Count > 0)
                    {
                        foreach (var err in errors) LogAction($"❌ PHP Test: {err}", Brushes.Red);
                    }
                    else
                    {
                        LogAction("✅ Пользовательские PHP-тесты пройдены.", Brushes.DarkGreen);
                    }

                    if (File.Exists(testFilePath)) File.Delete(testFilePath);
                }
                catch (Exception ex) { LogAction($"⚠️ PHP: Ошибка выполнения тестов: {ex.Message}", Brushes.Orange); }
            }
        }

        private bool ContainsPhpErrors(string html)
        {
            if (string.IsNullOrEmpty(html)) return false;
            // Типичные маркеры ошибок PHP в HTML-выводе
            string[] errorKeywords = { 
                "Fatal error:", 
                "Parse error:", 
                "Warning:", 
                "Notice:", 
                "Uncaught Error:", 
                "Stack trace:",
                "Deprecated:",
                "Strict Standards:"
            };
            
            // Ищем ключевые слова, обычно они в начале строки или внутри <br /> или <b>
            foreach (var kw in errorKeywords)
            {
                if (html.Contains(kw, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private async void RunValidation_Click(object sender, RoutedEventArgs e)
        {
            if (webView.CoreWebView2 == null || webViewTask.CoreWebView2 == null) return;
            if (_currentTask == null) { MessageBox.Show("Сначала выберите задачу!"); return; }

            await RunFullValidationAsync();

            string assignmentId = null;
            if (UserSession.IsTeacher)
            {
                var settings = SettingsManager.Load();
                var data = OrganizationRepository.Load(settings);
                // Пытаемся найти AssignmentId по DirectoryName
                var assignment = data.Assignments.FirstOrDefault(a => a.TaskDirectoryName == _currentTask.DirectoryName && a.TeacherId == UserSession.CurrentTeacher.Id);
                if (assignment == null)
                {
                    // Может быть он привязан к группе
                    assignment = data.Assignments.FirstOrDefault(a => a.TaskDirectoryName == _currentTask.DirectoryName);
                }
                assignmentId = assignment?.Id;
            }

            new ReportWindow(_currentReport, assignmentId, currentProjectPath).Show();
        }

        private async Task RunFullValidationAsync()
        {
            _detailedLog.Clear();
            _detailedLog.AppendLine($"--- ПОДРОБНЫЙ ЛОГ ПРОВЕРКИ ---");
            _detailedLog.AppendLine($"Задача: {_currentTask.Title}");
            _detailedLog.AppendLine($"Время начала: {DateTime.Now:G}");
            _detailedLog.AppendLine("--------------------------------");

            _currentReport = new ValidationReport { Title = $"Отчет: {_currentTask.Title}" };
            ErrorList.Items.Clear();
            LogAction($"🚀 Начинаем полную проверку задачи: {_currentTask.Title}...", Brushes.Blue);
            _testedInteractions.Clear();

            try
            {
                string currentUrl = webView.Source.ToString();
                if (string.IsNullOrEmpty(currentUrl)) return;

                var uri = new Uri(currentUrl);
                string baseUrl = uri.GetLeftPart(UriPartial.Authority) + "/";

                var crawler = new SiteCrawler(baseUrl);
                _allSiteUrls = await crawler.CrawlAsync();

                // Если краулер ничего не нашел (например, главная страница упала с 500 и ссылок нет),
                // мы все равно должны проверить главную страницу.
                if (_allSiteUrls.Count == 0)
                {
                    _allSiteUrls.Add(baseUrl);
                }

                LogAction($"✅ Найдено страниц: {_allSiteUrls.Count} (лимит обхода: 80)", Brushes.DarkGreen);

                var validatedPageKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var url in _allSiteUrls)
                {
                    string pageKey = SiteCrawler.NormalizePageUrl(url);
                    if (!validatedPageKeys.Add(pageKey))
                        continue;

                    var relativePath = new Uri(baseUrl).MakeRelativeUri(new Uri(pageKey)).ToString();
                    if (string.IsNullOrEmpty(relativePath)) relativePath = "index.php";

                    await RunSinglePageValidationAsync(pageKey, relativePath);
                }

                LogAction("✅ Полная валидация завершена.", Brushes.DarkGreen);

                // Сохраняем детальный лог во временный файл
                string logFile = Path.Combine(Path.GetTempPath(), $"ValidationLog_{Guid.NewGuid().ToString().Substring(0, 8)}.txt");
                File.WriteAllText(logFile, _detailedLog.ToString());
                _currentReport.DetailedLogPath = logFile;
            }
            catch (Exception ex) { LogAction($"❌ Ошибка: {ex.Message}", Brushes.Red); }
        }

        private async void CreateDebugTask_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var settings = SettingsManager.Load();
                string root = settings.CoursesRootPath;
                if (!Directory.Exists(root)) Directory.CreateDirectory(root);

                string debugTaskName = "Debug_Ultimate_Test";
                string taskDirPath = Path.Combine(root, debugTaskName);

                if (Directory.Exists(taskDirPath))
                {
                    try { Directory.Delete(taskDirPath, true); } catch { }
                }
                Directory.CreateDirectory(taskDirPath);

                var debugTask = new TaskModel
                {
                    Title = "Ultimate Debug: 3 Pages",
                    Description = "Комплексная проверка всех систем (DOM, CSS, JS, PHP).\n1. Главная: Стили и навигация.\n2. Behavior: Работа JS (обработка событий).\n3. Logic: Работа PHP (циклы и функции и БД).",
                    Complexity = "Средняя",
                    TimeLimit = "20 мин",
                    JsCheckEnabled = true,
                    JsAutoCompareEnabled = true,
                    PhpCheckEnabled = true,
                    PhpAutoCompareEnabled = true,
                    PhpCheckSyntax = true,
                    PhpStrictComparison = true, // Возвращаем STRICT по умолчанию для теста
                    DomCheckEnabled = true,
                    CssCheckEnabled = true,
                    JsTests = @"
                        if (window.location.href.indexOf('behavior.php') !== -1) {
                            const input = document.getElementById('inp');
                            const btn = document.getElementById('btn');
                            const res = document.getElementById('res');
                            if (!input || !btn || !res) return ['Элементы (input/btn/res) не найдены на странице'];
                            
                            input.value = 'Тестовый текст';
                            btn.click();
                            
                            await new Promise(r => setTimeout(r, 800));
                            if (res.innerText.indexOf('Тестовый текст') === -1) {
                                return ['JS не сработал: ожидалось Тестовый текст в блоке результата, но там: ' + res.innerText];
                            }
                        }
                        return [];"
                };

                // Save Metadata
                string metaPath = Path.Combine(taskDirPath, "task.json");
                File.WriteAllText(metaPath, JsonSerializer.Serialize(debugTask));

                // Reference & Template Content
                string styleCss = "body { font-family: sans-serif; background: #f0f0f0; margin: 0; } .card { background: white; padding: 20px; border-radius: 8px; border: 2px solid blue; margin: 20px; box-shadow: 0 4px 6px rgba(0,0,0,0.1); } h1 { color: #333; margin-top: 0; } .btn { padding: 8px 16px; background: blue; color: white; border: none; border-radius: 4px; cursor: pointer; } .btn:hover { background: darkblue; }";

                // PAGE 1: index.php
                string indexContent = @"<html><head><meta charset='UTF-8'><link rel='stylesheet' href='style.css'></head><body>
                    <div class='card'><h1>Страница 1: Стили</h1><p>Синяя рамка выше должна быть ровно 2px.</p>
                    <a id='next' href='behavior.php' class='btn' style='text-decoration:none;'>Перейти к JS -></a></div></body></html>";

                // PAGE 2: behavior.php
                string behaviorContent = @"<html><head><meta charset='UTF-8'><link rel='stylesheet' href='style.css'></head><body>
                    <div class='card'><h1>Страница 2: JavaScript</h1>
                    <p>Введите текст и нажмите кнопку:</p>
                    <input type='text' id='inp' placeholder='Введите что-то' style='padding:5px;'>
                    <button id='btn' class='btn'>Отправить</button>
                    <div id='res' style='margin-top:15px; padding:10px; background:#e3f2fd; border-radius:4px; font-weight:bold;'>Ждем ввода...</div>
                    <script>
                        document.getElementById('btn').onclick = () => {
                            const val = document.getElementById('inp').value;
                            if(val) document.getElementById('res').innerText = 'Вы ввели: ' + val;
                        };
                    </script>
                    <br><br><a href='logic.php' class='btn' style='background:green; text-decoration:none;'>Перейти к PHP -></a></div></body></html>";

                // PAGE 3: logic.php
                string logicContent = @"<html><head><meta charset='UTF-8'><link rel='stylesheet' href='style.css'></head><body>
                    <div class='card'><h1>Страница 3: PHP Логика</h1>
                    <p>Это страница с динамическим контентом (имитация БД).</p>
                    <p>Текущее время на сервере: <b><?php echo date('H:i:s'); ?></b></p>
                    <p>Список из PHP (цикл):</p>
                    <ul><?php for($i=1; $i<=3; $i++) echo '<li>Элемент #'.$i.' (значение: '.(5*$i).')</li>'; ?></ul>
                    <a href='index.php' class='btn' style='background:#666; text-decoration:none;'>Вернуться в начало</a></div></body></html>";

                // Create Encrypted Reference
                string refDir = Path.Combine(taskDirPath, ".reference");
                Directory.CreateDirectory(refDir);
                File.WriteAllBytes(Path.Combine(refDir, "style.css.enc"), TaskProtector.Encrypt(Encoding.UTF8.GetBytes(styleCss)));
                File.WriteAllBytes(Path.Combine(refDir, "index.php.enc"), TaskProtector.Encrypt(Encoding.UTF8.GetBytes(indexContent)));
                File.WriteAllBytes(Path.Combine(refDir, "behavior.php.enc"), TaskProtector.Encrypt(Encoding.UTF8.GetBytes(behaviorContent)));
                File.WriteAllBytes(Path.Combine(refDir, "logic.php.enc"), TaskProtector.Encrypt(Encoding.UTF8.GetBytes(logicContent)));

                // Create Student Projects
                string projectsDir = Path.Combine(root, "Ultimate_Student_Projects");
                if (Directory.Exists(projectsDir)) try { IOUtils.DeleteDirectoryRobust(projectsDir); } catch { }
                Directory.CreateDirectory(projectsDir);

                // PROJECT: Perfect
                string pDir = Path.Combine(projectsDir, "Project_Perfect");
                Directory.CreateDirectory(pDir);
                File.WriteAllText(Path.Combine(pDir, "style.css"), styleCss);
                File.WriteAllText(Path.Combine(pDir, "index.php"), indexContent);
                File.WriteAllText(Path.Combine(pDir, "behavior.php"), behaviorContent);
                File.WriteAllText(Path.Combine(pDir, "logic.php"), logicContent);

                // PROJECT: Broken
                string bDir = Path.Combine(projectsDir, "Project_Broken");
                Directory.CreateDirectory(bDir);
                File.WriteAllText(Path.Combine(bDir, "style.css"), styleCss.Replace("blue", "red").Replace("2px", "15px")); // CSS Fail (red 15px)
                File.WriteAllText(Path.Combine(bDir, "index.php"), indexContent.Replace("Страница 1", "СЛОМАННЫЙ ДОМ")); // DOM Fail

                // JS Fail - удаляем вообще логику клика
                string bBehavior = behaviorContent.Replace("document.getElementById('btn').onclick = () => {", "document.getElementById('btn').onclick = () => { /* ОШИБКА: НИЧЕГО НЕ ДЕЛАЕМ */ return; ");
                File.WriteAllText(Path.Combine(bDir, "behavior.php"), bBehavior);

                // PHP Fail - меняем логику цикла и даты
                string bLogic = logicContent.Replace("echo date('H:i:s')", "echo '2007-ГОД-ЭМО'")
                                            .Replace("5*$i", "($i * 999)");
                File.WriteAllText(Path.Combine(bDir, "logic.php"), bLogic);

                MessageBox.Show($"Создано расширенное задание (3 страницы) и 2 проекта.\n\nТестовая папка: {debugTaskName}\n\n1. Откройте задачу.\n2. Переключайтесь между 'Идеал' и 'Косяк'.\n3. Теперь валидатор проходит по ВСЕМ страницам и детально логирует ошибки.");

                DebugPerfectBtn.Visibility = Visibility.Visible;
                DebugBrokenBtn.Visibility = Visibility.Visible;

                _currentTask = debugTask;
                _currentTask.DirectoryName = debugTaskName;
                PrepareTask(taskDirPath);
                ActiveTaskTitle.Text = debugTask.Title;
                ActiveTaskDescription.Text = debugTask.Description;
            }
            catch (Exception ex) { MessageBox.Show($"Ошибка при создании теста: {ex.Message}"); }
        }

        private void DebugOpenPerfect_Click(object sender, RoutedEventArgs e)
        {
            var settings = SettingsManager.Load();
            string path = Path.Combine(settings.CoursesRootPath, "Ultimate_Student_Projects", "Project_Perfect");
            if (Directory.Exists(path)) OpenProjectFolder(path);
        }

        private void DebugOpenBroken_Click(object sender, RoutedEventArgs e)
        {
            var settings = SettingsManager.Load();
            string path = Path.Combine(settings.CoursesRootPath, "Ultimate_Student_Projects", "Project_Broken");
            if (Directory.Exists(path)) OpenProjectFolder(path);
        }

        private void OpenProjectFolder(string path)
        {
            try
            {
                _projectManager.OpenProject(path);
                currentProjectPath = path;
                _phpServer.StartServer(_phpPath, path);
                webView.Source = new Uri($"http://localhost:{_phpServer.Port}/index.php");
                LoadProjectTree(path);
                LogAction($"Открыт тестовый проект: {Path.GetFileName(path)}", Brushes.Blue);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message); }
        }

        private void ImportTaskJson_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog();
                dialog.Filter = "JSON files (*.json)|*.json";
                dialog.Title = "Выберите JSON файл задания";
                if (dialog.ShowDialog() == true)
                {
                    string json = File.ReadAllText(dialog.FileName);
                    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                    var task = JsonSerializer.Deserialize<TaskModel>(json, options);

                    if (task != null)
                    {
                        string taskDir = Path.GetDirectoryName(dialog.FileName);
                        task.DirectoryName = Path.GetFileName(taskDir);

                        _currentTask = task;
                        PrepareTask(taskDir);

                        ActiveTaskTitle.Text = task.Title;
                        ActiveTaskDescription.Text = task.Description;
                        ActiveTaskComplexity.Text = task.Complexity;
                        ActiveTaskTime.Text = task.TimeLimit;

                        LogAction($"📥 Задание импортировано из JSON: {task.Title}", Brushes.Blue);
                        MessageBox.Show($"Задание '{task.Title}' успешно загружено из файла.\n\nТеперь вы можете открыть папку с проектом студента и нажать 'Проверить'.");
                    }
                }
            }
            catch (Exception ex)
            {
                LogAction($"❌ Ошибка импорта JSON: {ex.Message}", Brushes.Red);
                MessageBox.Show($"Не удалось загрузить задание: {ex.Message}");
            }
        }

        private async Task<List<ElementData>> GetSnapshotAsync(Microsoft.Web.WebView2.Wpf.WebView2 browser)
        {
            string raw = await browser.CoreWebView2.ExecuteScriptAsync(ScanScript);
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return SafeDeserializeWebViewResult<List<ElementData>>(raw, options) ?? new List<ElementData>();
        }

        private List<string> GetDelta(List<ElementData> before, List<ElementData> after)
        {
            var delta = new List<string>();
            var beforeDict = new Dictionary<string, ElementData>();
            foreach (var b in before) beforeDict[b.Selector] = b;

            foreach (var a in after)
            {
                if (beforeDict.TryGetValue(a.Selector, out var b))
                {
                    if (a.Html != b.Html)
                        delta.Add($"Изменился контент [{a.Tag}{a.Selector}]: '{a.Text.Substring(0, Math.Min(a.Text.Length, 30))}'");
                    if (a.Classes != b.Classes)
                        delta.Add($"Изменились классы [{a.Tag}{a.Selector}]: {b.Classes} -> {a.Classes}");
                    if (a.Opacity != b.Opacity || a.Visibility != b.Visibility || a.Display != b.Display)
                        delta.Add($"Изменилась видимость [{a.Tag}{a.Selector}]: (Disp:{a.Display}, Opacity:{a.Opacity})");
                }
                else
                {
                    // Игнорируем появление мелких span, если это просто шум, но важны крупные блоки и кнопки
                    if (a.Tag == "BUTTON" || a.Tag == "A" || a.Tag == "DIV" || a.Text.Length > 5)
                        delta.Add($"Появился новый элемент: {a.Tag}{a.Selector} ({a.Text})");
                }
            }
            return delta;
        }

        private async Task CompareBehaviorAsync(string relativePath)
        {
            LogAction($"🕹️ Анализ поведения на: {relativePath}", Brushes.DarkBlue);
            _testedInteractions.Clear();
            var testedSimilarityKeys = new HashSet<string>();
            var checkboxGroupsCount = new Dictionary<string, int>();
            var checkboxGroupsFirstStudent = new Dictionary<string, InteractiveElement>();
            var checkboxGroupsFirstTask = new Dictionary<string, InteractiveElement>();
            var radioGroupsTested = new HashSet<string>();
            int testedCount = 0;
            bool stateDirty = true;

            try
            {
                string studentUrl = webView.Source.ToString();
                string taskUrl = webViewTask.Source.ToString();

                await Task.WhenAll(
                    webView.CoreWebView2.ExecuteScriptAsync(FillInputsScript),
                    webViewTask.CoreWebView2.ExecuteScriptAsync(FillInputsScript)
                );

                string studentIntRaw = await webView.CoreWebView2.ExecuteScriptAsync(GetInteractablesScript);
                string taskIntRaw = await webViewTask.CoreWebView2.ExecuteScriptAsync(GetInteractablesScript);

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var studentInt = SafeDeserializeWebViewResult<List<InteractiveElement>>(studentIntRaw, options) ?? new List<InteractiveElement>();
                var taskInt = SafeDeserializeWebViewResult<List<InteractiveElement>>(taskIntRaw, options) ?? new List<InteractiveElement>();

                foreach (var sEl in studentInt)
                {
                    if (testedCount >= MaxBehaviorInteractions)
                    {
                        LogAction($"   ℹ️ Достигнут лимит проверок ({MaxBehaviorInteractions}). Остальные элементы пропущены.", Brushes.Gray);
                        break;
                    }

                    string signature = $"{sEl.Tag}|{sEl.Text.ToLower()}|{sEl.Id}|{sEl.Href}";
                    if (_testedInteractions.Contains(signature)) continue;

                    // ОПТИМИЗАЦИЯ: Группировка похожих элементов (каталоги, списки)
                    string simKey = GetSimilarityKey(sEl);
                    bool isCheckbox = sEl.Tag == "INPUT" && sEl.Type == "checkbox";
                    bool isRadio = sEl.Tag == "INPUT" && sEl.Type == "radio";

                    if (isCheckbox)
                    {
                        checkboxGroupsCount.TryGetValue(simKey, out int count);
                        if (count >= 2) continue; // Тестируем только первые два из группы
                        checkboxGroupsCount[simKey] = count + 1;

                        // Запоминаем VIDs первого чекбокса для мульти-теста
                        if (count == 0)
                        {
                            checkboxGroupsFirstStudent[simKey] = sEl;
                            var tFirst = taskInt.FirstOrDefault(t => InteractiveElementsMatch(sEl, t));
                            if (tFirst != null) checkboxGroupsFirstTask[simKey] = tFirst;
                        }
                    }
                    else if (isRadio)
                    {
                        if (radioGroupsTested.Contains(simKey)) continue; // Только одну радиокнопку из группы
                        radioGroupsTested.Add(simKey);
                    }
                    else if (!string.IsNullOrEmpty(simKey) && testedSimilarityKeys.Contains(simKey))
                    {
                        _detailedLog.AppendLine($"      [INFO] Пропуск похожего элемента: <{sEl.Tag}> '{sEl.Text}' (группа {simKey})");
                        continue;
                    }

                    if (sEl.Tag == "A")
                    {
                        if (DynamicContentNormalizer.IsBrokenOrPlaceholderHref(sEl.Href))
                            continue;

                        try
                        {
                            string currentUrl = webView.Source.ToString();
                            var currentUri = new Uri(currentUrl);
                            var linkUri = new Uri(currentUri, sEl.Href);
                            if (linkUri.Host != currentUri.Host) continue;

                            if (_allSiteUrls.Count > 0)
                            {
                                string linkPath = linkUri.GetLeftPart(UriPartial.Path);
                                bool knownPage = _allSiteUrls.Any(u =>
                                    u.Equals(linkPath, StringComparison.OrdinalIgnoreCase));
                                if (!knownPage && linkUri.AbsolutePath != currentUri.AbsolutePath)
                                    continue;
                            }

                            if (linkUri.AbsolutePath == currentUri.AbsolutePath &&
                                string.IsNullOrEmpty(linkUri.Fragment) &&
                                string.IsNullOrEmpty(linkUri.Query)) continue;
                        }
                        catch { continue; }
                    }

                    var tEl = taskInt.FirstOrDefault(t => InteractiveElementsMatch(sEl, t));

                    if (tEl != null)
                    {
                        _testedInteractions.Add(signature);
                        if (!string.IsNullOrEmpty(simKey)) testedSimilarityKeys.Add(simKey);
                        LogAction($"👉 Проверка взаимодействия: <{sEl.Tag}> '{sEl.Text}'", Brushes.Gray);
                        testedCount++;

                        if (stateDirty)
                        {
                            await ReloadBehaviorPagesAsync(studentUrl, taskUrl);
                            stateDirty = false;
                        }

                        var sCleanRoot = await GetBehaviorSnapshotAsync(webView, webViewTask);

                        var sBefore = await GetBehaviorSnapshotAsync(webView, webViewTask);
                        var tBefore = await GetBehaviorSnapshotAsync(webViewTask, webView);

                        string sUrlBefore = webView.Source.ToString();
                        string tUrlBefore = webViewTask.Source.ToString();

                        checkboxGroupsCount.TryGetValue(simKey, out int cbIndex);
                        if (isCheckbox && cbIndex == 2 && checkboxGroupsFirstStudent.TryGetValue(simKey, out var firstStudent))
                        {
                            _detailedLog.AppendLine($"      [INFO] Тест мульти-интерактива: кликаю также первый чекбокс группы {simKey}.");
                            await TrackInteractionAsync(webView, firstStudent);
                            if (checkboxGroupsFirstTask.TryGetValue(simKey, out var firstTask))
                                await TrackInteractionAsync(webViewTask, firstTask);
                            await WaitForDomStableAsync(webView.CoreWebView2, webViewTask.CoreWebView2);
                        }

                        bool sOk = await TrackInteractionAsync(webView, sEl);
                        bool tOk = await TrackInteractionAsync(webViewTask, tEl);

                        if (!sOk || !tOk)
                            _detailedLog.AppendLine($"      [!] Ошибка взаимодействия: Студент={sOk}, Эталон={tOk}");

                        await WaitForDomStableAsync(webView.CoreWebView2, webViewTask.CoreWebView2);

                        bool sNav = webView.Source.ToString() != sUrlBefore;
                        bool tNav = webViewTask.Source.ToString() != tUrlBefore;

                        if (sNav != tNav)
                        {
                            LogAction($"   ❌ Разница навигации: Студент ушел на страницу ({sNav}), Эталон - ({tNav})", Brushes.Red);
                            stateDirty = true;
                        }
                        else if (!sNav)
                        {
                            var sAfter = await GetBehaviorSnapshotAsync(webView, webViewTask);
                            var tAfter = await GetBehaviorSnapshotAsync(webViewTask, webView);

                            var sDelta = GetDeltaObjects(sBefore, sAfter);
                            var tDelta = GetDeltaObjects(tBefore, tAfter);

                            _detailedLog.AppendLine($"      [JS ПРОВЕРКА] Ожидаемое поведение (Эталон): {tDelta.Count} изменений.");
                            foreach (var td in tDelta) _detailedLog.AppendLine($"          > {td.Type} у {td.Tag}{td.Selector}");

                            _detailedLog.AppendLine($"      [JS ПРОВЕРКА] Фактическое поведение (Студент): {sDelta.Count} изменений.");
                            if (sDelta.Count == 0) _detailedLog.AppendLine("          > Изменений в DOM не зафиксировано.");
                            foreach (var sd in sDelta) _detailedLog.AppendLine($"          > {sd.Type} у {sd.Tag}{sd.Selector}");

                            if (tDelta.Count == 0 && sDelta.Count == 0)
                            {
                                if (isCheckbox || isRadio)
                                {
                                    // ОСОБАЯ ПРОВЕРКА: Поиск кнопки "Применить/Отправить" для инпутов
                                    _detailedLog.AppendLine($"      [INFO] {sEl.Type} не вызвал прямого изменения. Поиск зависимых кнопок...");

                                    var applyKeywords = new[] { "apply", "submit", "filter", "search", "ok", "find", "применить", "отправить", "фильтр", "поиск", "ок", "найти", "купить", "buy" };

                                    var possibleButtons = studentInt.Where(b => b.Tag == "BUTTON" || b.Tag == "A" || b.Type == "submit" || b.Type == "button" || b.Type == "image")
                                                          .Where(b => b.Vid != sEl.Vid)
                                                          .Select(b => {
                                                              int score = 0;
                                                              // Приоритет элементам в том же контейнере
                                                              if (!string.IsNullOrEmpty(b.ParentInfo) && b.ParentInfo == sEl.ParentInfo) score += 50;
                                                              // Приоритет кнопкам над ссылками
                                                              if (b.Tag == "BUTTON" || b.Type == "submit") score += 20;
                                                              // Штраф за ссылки, ведущие на другие страницы
                                                              if (b.Tag == "A" && !string.IsNullOrEmpty(b.Href) && (b.Href.StartsWith("http") || b.Href.Contains(".php") || b.Href.Contains(".html"))) score -= 30;
                                                              // Бонус за ключевые слова
                                                              string btnText = b.Text.ToLower();
                                                              if (applyKeywords.Any(k => btnText.Contains(k))) score += 40;

                                                              return new { Btn = b, Score = score };
                                                          })
                                                          .Where(x => x.Score > 0) // Игнорируем явно не подходящие (например, "О проекте")
                                                          .OrderByDescending(x => x.Score)
                                                          .Take(2)
                                                          .ToList();

                                    bool foundInteraction = false;
                                    foreach (var item in possibleButtons)
                                    {
                                        var sBtn = item.Btn;
                                        var tBtn = taskInt.FirstOrDefault(t => t.Tag == sBtn.Tag && t.Text == sBtn.Text);
                                        if (tBtn == null) continue;

                                        _detailedLog.AppendLine($"      [JS ПРОВЕРКА] Нажимаю кнопку: <{sBtn.Tag}> '{sBtn.Text}' (score: {item.Score})");

                                        await TrackInteractionAsync(webView, sBtn);
                                        await TrackInteractionAsync(webViewTask, tBtn);
                                        await WaitForDomStableAsync(webView.CoreWebView2, webViewTask.CoreWebView2);

                                        var sAfterBtn = await GetBehaviorSnapshotAsync(webView, webViewTask);
                                        var tAfterBtn = await GetBehaviorSnapshotAsync(webViewTask, webView);

                                        var sDeltaBtn = GetDeltaObjects(sAfter, sAfterBtn);
                                        var tDeltaBtn = GetDeltaObjects(tAfter, tAfterBtn);

                                        if (tDeltaBtn.Count > 0)
                                        {
                                            _detailedLog.AppendLine($"      ✅ Найдена зависимость: {sEl.Type} + <{sBtn.Tag}> '{sBtn.Text}'");
                                            LogAction($"   👉 Взаимодействие с группой: {sEl.Type} + '{sBtn.Text}'", Brushes.Gray);

                                            // Если поведение эталона совпало с каким-то поведением студента
                                            if (sDeltaBtn.Count > 0)
                                            {
                                                LogAction("   ✅ JS: Сложное взаимодействие подтверждено.", Brushes.DarkGreen);
                                                foundInteraction = true;
                                                break;
                                            }
                                            else
                                            {
                                                LogAction($"   ❌ JS: В эталоне {sEl.Type}+кнопка дает эффект, а у вас нет.", Brushes.Red);
                                            }
                                        }
                                    }
                                    if (foundInteraction) { stateDirty = true; continue; }
                                }

                                LogAction("   ℹ️ JS: Статичный элемент (нет реакции в обоих окнах).", Brushes.Gray);
                                continue;
                            }

                            int confirmed = CompareBehaviorDeltas(sBefore, sAfter, tBefore, tAfter, sCleanRoot, sDelta, tDelta);

                            if (confirmed >= tDelta.Count && tDelta.Count > 0)
                            {
                                // Проверяем на лишние изменения (например, фильтр скрыл лишнее)
                                // Допуск +2 для разницы в технических элементах (например, лишний div-обертка или анимация)
                                if (Math.Abs(sDelta.Count - tDelta.Count) > 2)
                                {
                                    LogAction($"   ❌ JS: Поведение отличается. У вас {sDelta.Count} изменений, а в эталоне {tDelta.Count}.", Brushes.Red, "Фильтрация работает неточно (скрыто лишнее или показано не всё).");
                                }
                                else
                                {
                                    LogAction($"   ✅ JS: Поведение совпадает ({tDelta.Count} из {tDelta.Count} изменений найдены).", Brushes.DarkGreen);
                                }
                            }
                            else if (tDelta.Count > 0 && confirmed < tDelta.Count)
                            {
                                LogAction($"   ❌ JS: Ожидалось {tDelta.Count} изменений, а найдено {confirmed}.", Brushes.Red, "Скрипт не выполнил часть ожидаемых действий.");
                            }
                            else if (tDelta.Count == 0 && sDelta.Count > 0)
                            {
                                LogAction($"   ❌ JS: В эталоне этот клик ничего не меняет, а у студента произошло {sDelta.Count} изменений.", Brushes.Red);
                                foreach (var sd in sDelta.Take(3)) LogAction($"      👉 Лишнее изменение: {sd.Type} у {sd.Tag}", Brushes.Brown);
                                _detailedLog.AppendLine($"      [!] У студента обнаружены побочные эффекты, которых нет в задании.");
                            }

                            if (tDelta.Count > 0 || sDelta.Count > 0)
                                stateDirty = true;
                        }
                        else
                        {
                            LogAction("   🔗 Переход по ссылке (совпадает).", Brushes.Gray);
                            webView.CoreWebView2.GoBack();
                            webViewTask.CoreWebView2.GoBack();
                            await WaitForNavigationAsync(webView.CoreWebView2);
                            await WaitForNavigationAsync(webViewTask.CoreWebView2);
                            stateDirty = true;
                        }
                    }
                }
            }
            catch (Exception ex) { LogAction($"   ❌ Ошибка анализа поведения: {ex.Message}", Brushes.Red); }
        }

        private int CompareBehaviorDeltas(
            List<ElementData> sBefore, List<ElementData> sAfter,
            List<ElementData> tBefore, List<ElementData> tAfter,
            List<ElementData> sCleanRoot,
            List<DeltaItem> sDelta, List<DeltaItem> tDelta)
        {
            int confirmed = 0;
            var sDeltaPool = sDelta.ToList();
            var sDictAfter = sAfter.ToLookup(x => GetElementFingerprint(x));
            var tDictAfter = tAfter.ToLookup(x => GetElementFingerprint(x));
            var sInitialDict = sBefore.ToLookup(x => GetElementFingerprint(x));
            var sCleanDict = sCleanRoot.ToLookup(x => GetElementFingerprint(x));

            foreach (var td in tDelta)
            {
                var sd = sDeltaPool.FirstOrDefault(x => x.Type == td.Type && (
                    (!string.IsNullOrEmpty(td.Fingerprint) && x.Fingerprint == td.Fingerprint) ||
                    x.Selector == td.Selector));
                
                if (sd != null)
                {
                    sDeltaPool.Remove(sd);
                    confirmed++;
                    _detailedLog.AppendLine($"      ✅ СОВПАЛО: {td.Type} у {td.Tag}");
                    continue;
                }

                bool recovered = false;
                string lookupKey = !string.IsNullOrEmpty(td.Fingerprint) ? td.Fingerprint : td.Selector;
                
                var tFinal = tAfter.FirstOrDefault(x => GetElementFingerprint(x) == td.Fingerprint || x.Selector == td.Selector);
                var sFinal = sAfter.FirstOrDefault(x => GetElementFingerprint(x) == td.Fingerprint || x.Selector == td.Selector);

                if (tFinal != null && sFinal != null)
                {
                    var sInitial = sBefore.FirstOrDefault(x => GetElementFingerprint(x) == td.Fingerprint || x.Selector == td.Selector);
                    var sRoot = sCleanRoot.FirstOrDefault(x => GetElementFingerprint(x) == td.Fingerprint || x.Selector == td.Selector);

                    if (td.Type == "Content")
                    {
                        string sText = sFinal.Text?.Trim() ?? "";
                        string tText = tFinal.Text?.Trim() ?? "";
                        string sHtml = sFinal.Html?.Trim() ?? "";
                        string tHtml = tFinal.Html?.Trim() ?? "";
                        
                        if ((DynamicContentNormalizer.TextsEquivalent(sText, tText) || sHtml == tHtml ||
                             DynamicContentNormalizer.HtmlEquivalent(sHtml, tHtml)) &&
                            (sInitial == null || sText != sInitial.Text || sHtml != sInitial.Html))
                            recovered = true;
                    }
                    else if (td.Type == "Classes")
                    {
                        if (sFinal.Classes == tFinal.Classes && (sInitial == null || sFinal.Classes != sInitial.Classes))
                            recovered = true;
                    }
                    else if (td.Type == "Visibility")
                    {
                        if (sFinal.Display == tFinal.Display &&
                            sFinal.Visibility == tFinal.Visibility &&
                            sFinal.Opacity == tFinal.Opacity)
                            recovered = true;
                    }
                }

                if (recovered)
                {
                    confirmed++;
                    _detailedLog.AppendLine($"      ✅ СОВПАЛО (прямое сравнение): {td.Type} у {td.Tag}");
                }
                else
                {
                    LogAction($"   ❌ JS: В эталоне должен измениться {td.Type} у {td.Tag}, а у вас этого не произошло.", Brushes.Red);
                    _detailedLog.AppendLine($"      ❌ ПРОПУЩЕНО: {td.Type} у {td.Tag}");
                }
            }

            return confirmed;
        }

        public class DeltaItem
        {
            public string Type { get; set; }
            public string Selector { get; set; }
            public string Fingerprint { get; set; }
            public string Tag { get; set; }
            public string Value { get; set; }
        }

        private List<DeltaItem> GetDeltaObjects(List<ElementData> before, List<ElementData> after)
        {
            var delta = new List<DeltaItem>();
            var beforeMap = before.ToLookup(GetElementFingerprint);
            var afterMap = after.ToLookup(GetElementFingerprint);

            var allFps = beforeMap.Select(g => g.Key).Union(afterMap.Select(g => g.Key)).Distinct();

            foreach (var fp in allFps)
            {
                var bList = beforeMap[fp].ToList();
                var aList = afterMap[fp].ToList();

                int common = Math.Min(bList.Count, aList.Count);

                for (int i = 0; i < common; i++)
                {
                    var b = bList[i];
                    var a = aList[i];

                    bool contentChanged = a.Html != b.Html;
                    if (contentChanged && DynamicContentNormalizer.TextsEquivalent(a.Text, b.Text))
                        contentChanged = false;

                    if (contentChanged)
                        delta.Add(new DeltaItem { Type = "Content", Selector = a.Selector, Fingerprint = fp, Tag = a.Tag, Value = a.Text });
                    if (a.Classes != b.Classes)
                        delta.Add(new DeltaItem { Type = "Classes", Selector = a.Selector, Fingerprint = fp, Tag = a.Tag, Value = a.Classes });
                    if (a.Opacity != b.Opacity || a.Visibility != b.Visibility || a.Display != b.Display)
                        delta.Add(new DeltaItem { Type = "Visibility", Selector = a.Selector, Fingerprint = fp, Tag = a.Tag });
                }

                if (aList.Count > bList.Count)
                {
                    for (int i = common; i < aList.Count; i++)
                    {
                        var a = aList[i];
                        if (a.Tag == "BUTTON" || a.Tag == "A" || a.Tag == "IMG" || (a.Text != null && a.Text.Length > 3))
                            delta.Add(new DeltaItem { Type = "Addition", Selector = a.Selector, Fingerprint = fp, Tag = a.Tag, Value = a.Text });
                    }
                }

                if (bList.Count > aList.Count)
                {
                    for (int i = common; i < bList.Count; i++)
                    {
                        var b = bList[i];
                        delta.Add(new DeltaItem { Type = "Removal", Selector = b.Selector, Fingerprint = fp, Tag = b.Tag, Value = b.Text });
                    }
                }
            }
            return delta;
        }

        public class InteractiveElement
        {
            public int Vid { get; set; }
            public string Tag { get; set; }
            public string Type { get; set; }
            public string Name { get; set; }
            public string Text { get; set; }
            public string Id { get; set; }
            public string Classes { get; set; }
            public string Href { get; set; }
            public string ParentInfo { get; set; }
        }

        public class MutationData
        {
            public string Type { get; set; }
            public string Target { get; set; }
            public string Attribute { get; set; }
            public string NewValue { get; set; }
        }

        private T SafeDeserializeWebViewResult<T>(string rawJson, JsonSerializerOptions options = null)
        {
            if (string.IsNullOrWhiteSpace(rawJson) || rawJson == "null") return default;

            try
            {
                // Попытка 1: Если это строка, содержащая JSON (как от JSON.stringify)
                using (JsonDocument doc = JsonDocument.Parse(rawJson))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.String)
                    {
                        string innerJson = doc.RootElement.GetString();
                        if (string.IsNullOrEmpty(innerJson)) return default;
                        return JsonSerializer.Deserialize<T>(innerJson, options);
                    }

                    // Попытка 2: Если это уже готовый JSON объект/массив
                    return JsonSerializer.Deserialize<T>(rawJson, options);
                }
            }
            catch
            {
                // Попытка 3: Ручная очистка, если попалась экстремально экранированная строка (по совету из кода инспектора)
                try
                {
                    if (rawJson.StartsWith("\"") && rawJson.EndsWith("\""))
                    {
                        string cleaned = rawJson.Substring(1, rawJson.Length - 2)
                                                 .Replace("\\\"", "\"")
                                                 .Replace("\\\\", "\\");
                        return JsonSerializer.Deserialize<T>(cleaned, options);
                    }
                }
                catch { }
                return default;
            }
        }

        private string GetSimilarityKey(InteractiveElement el)
        {
            if (el == null) return "";

            // ОСОБАЯ ЛОГИКА ДЛЯ ИНПУТОВ
            if (el.Tag == "INPUT")
            {
                if (el.Type == "radio" && !string.IsNullOrEmpty(el.Name))
                {
                    // Радиокнопки одной группы — это одно и то же поведение
                    return $"RADIO_GROUP|{el.Name}";
                }
                if (el.Type == "checkbox")
                {
                    // Чекбоксы группируем по классам (обычно в фильтрах они одинаковые)
                    string cls = string.Join(".", (el.Classes ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).OrderBy(c => c));
                    return $"CHECKBOX_GROUP|{cls}";
                }
            }

            // Нормализуем Href
            string normalizedHref = "";
            if (!string.IsNullOrEmpty(el.Href))
            {
                normalizedHref = System.Text.RegularExpressions.Regex.Replace(el.Href, @"\d+", "N");
            }

            // Нормализуем классы
            string normalizedClasses = "";
            if (!string.IsNullOrEmpty(el.Classes))
            {
                normalizedClasses = string.Join(".", el.Classes.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).OrderBy(c => c));
            }

            if (!string.IsNullOrEmpty(normalizedHref))
            {
                return $"{el.Tag}|{normalizedClasses}|{normalizedHref}";
            }

            return $"{el.Tag}|{normalizedClasses}|{el.Text}";
        }

        private void CompareSites(List<ElementData> student, List<ElementData> task)
        {
            if (task == null || task.Count == 0)
            {
                LogAction("   ℹ️ На странице эталона нет элементов для сравнения.", Brushes.Gray);
                return;
            }

            if (student == null || student.Count == 0)
            {
                LogAction("   ❌ Структура: На странице студента библиотека элементов пуста.", Brushes.Red);
                return;
            }

            int errors = 0;
            var taskDict = task.GroupBy(x => x.Selector).ToDictionary(g => g.Key, g => g.First());
            var studentDict = student.GroupBy(x => x.Selector).ToDictionary(g => g.Key, g => g.First());
            var studentByFingerprint = student
                .GroupBy(GetElementFingerprint)
                .ToDictionary(g => g.Key, g => g.First());

            CssValidationHelper.InvalidateCache(currentProjectPath);
            CssValidationHelper.InvalidateCache(_tempTaskPath);
            var studentCssRules = CssValidationHelper.GetProjectCssRules(currentProjectPath);
            var referenceCssRules = CssValidationHelper.GetProjectCssRules(_tempTaskPath);

            foreach (var t in task)
            {
                string elName = $"<{t.Tag}> " + (t.Text.Length > 0 ? $"'{t.Text}'" : "");
                string tFp = GetElementFingerprint(t);
                _detailedLog.AppendLine($"\n--- ПРОВЕРКА ЭЛЕМЕНТА {elName} ---");
                _detailedLog.AppendLine($"      Fingerprint: {tFp}");
                _detailedLog.AppendLine($"      Селектор в эталоне: {t.Selector}");

                ElementData? s = null;
                if (!studentByFingerprint.TryGetValue(tFp, out s) &&
                    !studentDict.TryGetValue(t.Selector, out s))
                {
                    s = student.FirstOrDefault(x => x.Tag == t.Tag &&
                        DynamicContentNormalizer.TextsEquivalent(x.Text, t.Text) && !taskDict.ContainsKey(x.Selector));

                    if (s != null)
                    {
                        _detailedLog.AppendLine($"      [INFO] Элемент найден по тегу+тексту ({s.Selector})");
                    }
                    else
                    {
                        if (_currentTask == null || _currentTask.DomCheckEnabled)
                        {
                            LogAction($"❌ Структура: Элемент {elName} не найден у студента.", Brushes.Red, $"Ожидался fingerprint: {tFp}");
                            errors++;
                        }
                        continue;
                    }
                }
                else if (s != null && s.Selector != t.Selector)
                {
                    _detailedLog.AppendLine($"      [INFO] Сопоставлен по fingerprint ({s.Selector} ↔ {t.Selector})");
                }

                if (s == null) continue;

                if (s.Tag != t.Tag)
                {
                    LogAction($"❌ Структура: Элемент {t.Selector} имеет неверный тег. У вас: <{s.Tag}>, ожидалось: <{t.Tag}>", Brushes.Red);
                    errors++; continue;
                }

                bool textMatch = DynamicContentNormalizer.TextsEquivalent(s.Text, t.Text);
                _detailedLog.AppendLine($"      - Текст: Студент='{s.Text.Trim()}', Эталон='{t.Text.Trim()}' ({(textMatch ? "OK" : "ОШИБКА")})");

                if ((_currentTask == null || _currentTask.DomCheckEnabled) && s.Text != t.Text)
                {
                    if (!textMatch)
                    {
                        LogAction($"📝 {elName}: Текст не совпадает. У вас: '{s.Text}', ожидалось: '{t.Text}'", Brushes.Brown);
                        errors++;
                    }
                }

                if (_currentTask == null || _currentTask.CssCheckEnabled)
                {
                    errors += CompareElementCss(s, t, elName, studentCssRules, referenceCssRules);
                }
            }

            if (student.Count > task.Count + 10)
            {
                LogAction($"📏 Предупреждение: у студента на {student.Count - task.Count} элементов больше, чем в эталоне.", Brushes.Orange);
            }

            if (errors == 0)
            {
                LogAction("🎉 Проверка верстки и структуры успешно пройдена.", Brushes.DarkGreen);
            }
        }

        private int CompareElementCss(
            ElementData s, ElementData t, string elName,
            List<CssRuleRecord> studentCssRules, List<CssRuleRecord> referenceCssRules)
        {
            int errors = 0;
            string elementId = CssValidationHelper.ExtractIdFromSelector(t.Selector) ?? CssValidationHelper.ExtractIdFromSelector(s.Selector);
            string classes = !string.IsNullOrWhiteSpace(t.Classes) ? t.Classes : s.Classes;

            s.DefinedStyles.TryGetValue("width", out var sInlineW);
            s.DefinedStyles.TryGetValue("height", out var sInlineH);
            t.DefinedStyles.TryGetValue("width", out var tInlineW);
            t.DefinedStyles.TryGetValue("height", out var tInlineH);

            _detailedLog.AppendLine("      - [CSS] Сравнение стилей:");

            foreach (var styleKvp in t.Styles)
            {
                string prop = styleKvp.Key;
                string tVal = styleKvp.Value ?? "";

                if (!s.Styles.TryGetValue(prop, out string sVal))
                    continue;

                sVal ??= "";

                if (prop.Equals("opacity", StringComparison.OrdinalIgnoreCase))
                {
                    float o1 = CssValidationHelper.ParsePx(sVal);
                    float o2 = CssValidationHelper.ParsePx(tVal);
                    if (Math.Abs(o1 - o2) <= 0.1f)
                    {
                        _detailedLog.AppendLine($"        * {prop}: OK (допуск анимации: {sVal} ~ {tVal})");
                        continue;
                    }
                }

                s.DefinedStyles.TryGetValue(prop, out string sDefinedInline);
                t.DefinedStyles.TryGetValue(prop, out string tDefinedInline);

                string? sDeclared = CssValidationHelper.GetDeclaredValue(studentCssRules, t.Tag, elementId, classes, prop, sDefinedInline);
                string? tDeclared = CssValidationHelper.GetDeclaredValue(referenceCssRules, t.Tag, elementId, classes, prop, tDefinedInline);

                var verdict = CssValidationHelper.CompareComputedProperty(prop, sVal, tVal, sDeclared, tDeclared);

                if (verdict == CssCompareVerdict.Match)
                {
                    _detailedLog.AppendLine($"        * {prop}: OK ({sVal})");
                    continue;
                }

                if (verdict == CssCompareVerdict.DynamicLayout)
                {
                    _detailedLog.AppendLine($"        * {prop}: Студент='{sVal}', Эталон='{tVal}' (OK: динамика, код: S=[{sDeclared ?? "auto"}], T=[{tDeclared ?? "auto"}])");
                    continue;
                }

                _detailedLog.AppendLine($"        * {prop}: Студент='{sVal}', Эталон='{tVal}' (ОШИБКА, код: S=[{sDeclared ?? "-"}], T=[{tDeclared ?? "-"}])");
                errors += LogCssMismatch(elName, prop, sVal, tVal, s);
            }

            // Размеры из layout (bounding box) — отдельно от computed width/height
            foreach (var dim in new[] { ("width", s.Width, t.Width), ("height", s.Height, t.Height) })
            {
                var dimVerdict = CssValidationHelper.CompareBoundingSize(
                    dim.Item1, dim.Item2 ?? "", dim.Item3 ?? "",
                    studentCssRules, referenceCssRules,
                    t.Tag, elementId, classes,
                    sInlineW, sInlineH, tInlineW, tInlineH);

                if (dimVerdict == CssCompareVerdict.Match || dimVerdict == CssCompareVerdict.DynamicLayout)
                {
                    if (dimVerdict == CssCompareVerdict.DynamicLayout && dim.Item2 != dim.Item3)
                        _detailedLog.AppendLine($"        * {dim.Item1}(layout): Студент='{dim.Item2}', Эталон='{dim.Item3}' (OK: динамический layout)");
                    continue;
                }

                _detailedLog.AppendLine($"        * {dim.Item1}(layout): Студент='{dim.Item2}', Эталон='{dim.Item3}' (ОШИБКА в коде)");
                if (t.Tag is "DIV" or "BUTTON" or "A" or "SECTION" or "FORM" or "IMG")
                    LogAction($"📏 {elName}: Размер {dim.Item1} {dim.Item2} (ожидалось {dim.Item3})", Brushes.Blue);
                else
                    LogAction($"📏 {elName}: {dim.Item1} {dim.Item2} vs {dim.Item3}", Brushes.Orange);
                errors++;
            }

            foreach (var sStyle in s.Styles)
            {
                string prop = sStyle.Key;
                string sVal = sStyle.Value;

                if (!t.Styles.ContainsKey(prop))
                {
                    bool isSignificant = false;
                    if (prop == "boxShadow" && sVal != "none") isSignificant = true;
                    else if (prop == "textDecoration" && sVal != "none solid rgb(0, 0, 0)" && sVal != "none") isSignificant = true;
                    else if (prop == "textTransform" && sVal != "none") isSignificant = true;

                    if (isSignificant)
                    {
                        LogAction($"⚠️ {elName}: Лишнее свойство {prop}: {sVal}", Brushes.Orange);
                        _detailedLog.AppendLine($"      - [Extra CSS] {prop}: {sVal}");
                    }
                }
            }

            return errors;
        }

        private int LogCssMismatch(string elName, string prop, string sVal, string tVal, ElementData s)
        {
            if (prop == "color")
                LogAction($"🎨 {elName}: Цвет текста {sVal} (ожидался {tVal})", Brushes.DarkOrange);
            else if (prop == "backgroundColor")
                LogAction($"🎨 {elName}: Фон {sVal} (ожидался {tVal})", Brushes.DarkOrange);
            else if (prop == "fontSize")
                LogAction($"⚠️ {elName}: Шрифт {sVal} (ожидался {tVal})", Brushes.Brown);
            else if (prop is "display" or "visibility")
                LogAction($"👁️ {elName}: Состояние {sVal} (ожидалось {tVal})", Brushes.Purple);
            else if (prop.Contains("border", StringComparison.OrdinalIgnoreCase))
                LogAction($"📐 {elName}: Параметр рамки {prop} отличается ({sVal} vs {tVal})", Brushes.DeepPink);
            else if (prop is "width" or "height")
                LogAction($"📏 {elName}: {prop} {sVal} (ожидалось {tVal}), layout {s.Width}x{s.Height}", Brushes.Blue);
            else
                LogAction($"⚠️ {elName}: Свойство {prop} отличается. У студента {sVal}, в эталоне {tVal}", Brushes.Orange);
            return 1;
        }

        private float ParseSize(string sizeStr)
        {
            string val = sizeStr.Replace("px", "").Replace(",", ".").Trim();
            return float.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out float res) ? res : 0;
        }

        // Помощник для парсинга "16px" или "16.5px"
        private float ParseFontSize(string sizeStr)
        {
            string clean = sizeStr.Replace("px", "").Replace(",", ".");
            return float.TryParse(clean, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out float res) ? res : 0;
        }

        private void ViewMySubmissions_Click(object sender, RoutedEventArgs e)
        {
            var win = new StudentSubmissionsWindow(currentProjectPath);
            win.Owner = this;
            win.ShowDialog();
        }

        private void ViewSubmissions_Click(object sender, RoutedEventArgs e)
        {
            var win = new TeacherSubmissionsWindow();
            win.Owner = this;
            if (win.ShowDialog() == true)
            {
                if (win.RequestedBatchCheck && win.BatchSubmissions != null)
                {
                    _ = RunBatchValidationAsync(win.BatchSubmissions);
                    return;
                }

                if (win.RequestedProjectOpen && win.ResultSubmission != null)
                {
                    var settings = SettingsManager.Load();
                    var orgData = OrganizationRepository.Load(settings);
                    var assignment = orgData.Assignments.FirstOrDefault(a => a.Id == win.ResultSubmission.AssignmentId);
                    
                    if (assignment != null)
                    {
                        // 1. Открываем задачу
                        string taskPath = Path.Combine(settings.CoursesRootPath, assignment.TaskDirectoryName);
                        string taskJson = Path.Combine(taskPath, "task.json");
                        if (File.Exists(taskJson))
                        {
                            try
                            {
                                var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(taskJson));
                                task.DirectoryName = assignment.TaskDirectoryName;
                                LoadTaskDirect(task, taskPath);
                            }
                            catch (Exception ex) { MessageBox.Show("Ошибка загрузки метаданных задачи: " + ex.Message); }
                        }

                        // 2. Открываем проект студента (используем путь из окна, он может быть историческим)
                        string pathToOpen = win.RequestedProjectPath ?? win.ResultSubmission.ProjectPath;

                        if (Directory.Exists(pathToOpen))
                        {
                            OpenProjectDirect(pathToOpen);
                        }
                        else
                        {
                            MessageBox.Show("Папка проекта студента не найдена: " + pathToOpen);
                        }
                    }
                }
            }
        }

        private async Task RunBatchValidationAsync(List<Submission> submissions)
        {
            var settings = SettingsManager.Load();
            var data = OrganizationRepository.Load(settings);
            
            var batchWin = new BatchValidationReportWindow(submissions, data);
            batchWin.Owner = this;
            batchWin.Show();

            foreach (var s in submissions)
            {
                var assignment = data.Assignments.FirstOrDefault(a => a.Id == s.AssignmentId);
                if (assignment == null) continue;

                // Open Task
                string taskPath = Path.Combine(settings.CoursesRootPath, assignment.TaskDirectoryName);
                string taskJson = Path.Combine(taskPath, "task.json");
                if (File.Exists(taskJson))
                {
                    try
                    {
                        var task = JsonSerializer.Deserialize<TaskModel>(File.ReadAllText(taskJson));
                        task.DirectoryName = assignment.TaskDirectoryName;
                        LoadTaskDirect(task, taskPath);
                    }
                    catch { continue; }
                }

                // Open Project
                if (!Directory.Exists(s.ProjectPath))
                {
                    batchWin.SetReport(s.Id, "Ошибка: Папка проекта не найдена.", false, true);
                    continue;
                }
                OpenProjectDirect(s.ProjectPath);

                // Run Validation
                ErrorList.Items.Clear();
                _detailedLog.Clear();
                
                // We need to wait for navigation and stabilization
                await Task.Delay(1000); 

                await RunFullValidationAsync();

                string report = _detailedLog.ToString();
                bool hasErrors = ErrorList.Items.Cast<ValidationLogEntry>().Any(l => l.IsError);
                bool hasSuccess = ErrorList.Items.Cast<ValidationLogEntry>().Any(l => l.IsSuccess);

                batchWin.SetReport(s.Id, report, !hasErrors && hasSuccess, hasErrors, _currentReport);

                // Save report to submission history
                string reportPath = Path.Combine(s.ProjectPath, "validation_report_last.json");
                try { File.WriteAllText(reportPath, JsonSerializer.Serialize(_currentReport)); } catch {}

                var msg = new SubmissionMessage
                {
                    AuthorId = UserSession.CurrentTeacher?.Id ?? "System",
                    AuthorName = UserSession.CurrentTeacher?.FullName ?? "Автопроверка",
                    AuthorRole = "Teacher",
                    Text = "Запуск автоматической проверки. Сформирован отчёт.",
                    Timestamp = DateTime.Now.ToString("o"),
                    ValidationReportPath = reportPath,
                    IsInternal = true
                };
                s.History.Add(msg);
                s.Status = "Checked";
                s.CheckedAt = DateTime.Now.ToString("o");
                OrganizationRepository.SaveSubmission(settings, s);
            }

            batchWin.FinishBatch();
            MessageBox.Show("Мультипроверка завершена.");
        }

        private void LoadTaskDirect(TaskModel task, string taskPath)
        {
            _currentTask = task;
            CleanupTempTask();
            PrepareTask(taskPath);
            LogAction($"Открыто задание для проверки: {task.Title}", Brushes.DarkBlue);

            ActiveTaskTitle.Text = task.Title;
            ActiveTaskDescription.Text = string.IsNullOrEmpty(task.Description) ? "Описание отсутствует." : task.Description;
            ActiveTaskComplexity.Text = task.Complexity;
            ActiveTaskTime.Text = task.TimeLimit;

            ActiveTaskMaterialsPanel.Children.Clear();
        }

        private void OpenProjectDirect(string path)
        {
            _projectManager.OpenProject(path);
            currentProjectPath = _projectManager.CurrentProjectPath;
            LoadProjectTree(currentProjectPath);
            ProcessAllProjectFiles(currentProjectPath);
            _phpServer.StartServer(_phpPath, currentProjectPath);
            StartMySqlServer();

            webView.Source = new Uri($"http://localhost:{_phpServer.Port}/index.php");
        }

        // 1. Обработка открытия задачи
        private void SubmitForReview_Click(object sender, RoutedEventArgs e)
        {
            if (_currentTask == null)
            {
                MessageBox.Show("Сначала выберите задачу.");
                return;
            }

            if (string.IsNullOrEmpty(currentProjectPath))
            {
                MessageBox.Show("Проект не открыт.");
                return;
            }

            if (!UserSession.IsStudent || UserSession.CurrentStudent == null)
            {
                MessageBox.Show("Только студенты могут сдавать работы на проверку.");
                return;
            }

            var settings = SettingsManager.Load();
            var orgData = OrganizationRepository.Load(settings);

            // Находим назначение для этого студента и этой задачи
            string taskRelPath = OrganizationRepository.NormalizeTaskPath(_currentTask.DirectoryName);
            var assignment = orgData.Assignments.FirstOrDefault(a =>
                OrganizationRepository.NormalizeTaskPath(a.TaskDirectoryName) == taskRelPath &&
                (a.TargetType == AssignmentTargetType.Group && a.GroupId == UserSession.CurrentStudent.GroupId ||
                 a.TargetType == AssignmentTargetType.Students && a.StudentIds.Contains(UserSession.CurrentStudent.Id))
            );

            if (assignment == null)
            {
                MessageBox.Show("Это задание не назначено вам официально.");
                return;
            }

            var existingSubmission = orgData.Submissions.FirstOrDefault(s => s.AssignmentId == assignment.Id && s.StudentId == UserSession.CurrentStudent.Id);

            var dialog = new SubmitProjectDialog();
            dialog.Owner = this;

            if (dialog.ShowDialog() == true)
            {
                // Handle attachments
                string projectAttachmentsDir = Path.Combine(currentProjectPath, "Attachments");
                if (!Directory.Exists(projectAttachmentsDir))
                    Directory.CreateDirectory(projectAttachmentsDir);

                var finalAttachments = new List<TaskAttachment>();
                foreach (var att in dialog.Attachments)
                {
                    string destFile = Path.Combine(projectAttachmentsDir, att.FileName);
                    try
                    {
                        File.Copy(att.RelativePath, destFile, true);
                        finalAttachments.Add(new TaskAttachment 
                        { 
                            FileName = att.FileName, 
                            RelativePath = Path.Combine("Attachments", att.FileName) 
                        });
                    }
                    catch (Exception ex) { MessageBox.Show($"Ошибка копирования файла {att.FileName}: {ex.Message}"); }
                }

                // Copy project to managed common directory
                string submissionsRoot = settings.SubmissionsRootPath;
                if (string.IsNullOrEmpty(submissionsRoot))
                    submissionsRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Submissions");

                string submissionDateName = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string studentSubPath = Path.Combine(submissionsRoot, assignment.Id, UserSession.CurrentStudent.Id, submissionDateName);
                
                try
                {
                    IOUtils.CopyDirectory(currentProjectPath, studentSubPath);
                }
                catch (Exception ex) 
                { 
                    MessageBox.Show($"Ошибка архивации проекта: {ex.Message}\nБудет использован локальный путь.");
                    studentSubPath = currentProjectPath;
                }

                var msg = new SubmissionMessage
                {
                    AuthorId = UserSession.CurrentStudent.Id,
                    AuthorName = UserSession.CurrentStudent.FullName,
                    AuthorRole = "Student",
                    Text = dialog.Comment,
                    Timestamp = DateTime.Now.ToString("o"),
                    ProjectPath = studentSubPath,
                    Attachments = finalAttachments
                };

                if (existingSubmission != null)
                {
                    existingSubmission.History.Add(msg);
                    existingSubmission.Status = "Resubmitted";
                    existingSubmission.SubmittedAt = DateTime.Now.ToString("o");
                    existingSubmission.IsReadByTeacher = false;
                    existingSubmission.ProjectPath = studentSubPath;
                    OrganizationRepository.SaveSubmission(settings, existingSubmission);
                }
                else
                {
                    var submission = new Submission
                    {
                        AssignmentId = assignment.Id,
                        StudentId = UserSession.CurrentStudent.Id,
                        SubmittedAt = DateTime.Now.ToString("o"),
                        ProjectPath = studentSubPath,
                        Status = "Sent",
                        IsReadByTeacher = false
                    };
                    submission.History.Add(msg);
                    OrganizationRepository.SaveSubmission(settings, submission);
                }

                LogAction("✅ Проект успешно отправлен на проверку!", Brushes.DarkGreen);
                MessageBox.Show("Ваша работа отправлена преподавателю.");
            }
        }

        private void OpenTask_Click(object sender, RoutedEventArgs e)
        {
            var selectionWin = new TaskSelectionWindow();
            selectionWin.Owner = this;

            if (selectionWin.ShowDialog() == true)
            {
                TaskModel task = selectionWin.SelectedTask;
                _currentTask = task;
                var settings = SettingsManager.Load();
                string taskPath = Path.Combine(settings.CoursesRootPath, task.DirectoryName);

                // Очищаем старую временную папку если была
                CleanupTempTask();

                PrepareTask(taskPath);
                LogAction($"Выбрана задача: {task.Title}", Brushes.DarkGreen);

                // Обновляем UI вкладки "Задача"
                ActiveTaskTitle.Text = task.Title;
                ActiveTaskDescription.Text = string.IsNullOrEmpty(task.Description) ? "Описание отсутствует." : task.Description;
                ActiveTaskComplexity.Text = task.Complexity;
                ActiveTaskTime.Text = task.TimeLimit;

                // Отображаем материалы
                ActiveTaskMaterialsPanel.Children.Clear();
                if (task.Attachments != null && task.Attachments.Count > 0)
                {
                    foreach (var attachment in task.Attachments)
                    {
                        Button attachBtn = new Button
                        {
                            Content = "📎 " + attachment.FileName,
                            Style = (Style)FindResource("MaterialButton"),
                            Margin = new Thickness(0, 0, 0, 5),
                            HorizontalContentAlignment = HorizontalAlignment.Left,
                            Tag = attachment
                        };
                        attachBtn.Click += (s, args) =>
                        {
                            try
                            {
                                string fullPath = Path.Combine(taskPath, attachment.RelativePath);
                                if (File.Exists(fullPath))
                                {
                                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true });
                                }
                                else MessageBox.Show("Файл не найден.");
                            }
                            catch (Exception ex) { MessageBox.Show($"Ошибка: {ex.Message}"); }
                        };
                        ActiveTaskMaterialsPanel.Children.Add(attachBtn);
                    }
                }
                else
                {
                    var noMaterialsText = new TextBlock
                    {
                        Text = "Нет прикрепленных материалов",
                        FontSize = 12,
                        Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#999999")),
                        FontStyle = FontStyles.Italic
                    };
                    ActiveTaskMaterialsPanel.Children.Add(noMaterialsText);
                }

                TaskProgressBar.Value = 0;
                TaskProgressText.Text = "0% выполнено";

                // Предложить создать проект для этой задачи
                var result = MessageBox.Show(
                    "Хотите создать новый проект для выполнения этой задачи на основе ее шаблона?",
                    "Создание проекта",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    var dialog = new Microsoft.Win32.OpenFolderDialog();
                    dialog.Title = "Выберите пустую папку для нового проекта";
                    if (dialog.ShowDialog() == true)
                    {
                        string newProjectPath = dialog.FolderName;

                        // Копируем и расшифровываем файлы задачи в новую папку
                        foreach (var file in Directory.GetFiles(taskPath, "*.enc", SearchOption.AllDirectories))
                        {
                            string relativePath = Path.GetRelativePath(taskPath, file);
                            if (relativePath.StartsWith(".reference" + Path.DirectorySeparatorChar) || relativePath.StartsWith(".reference" + Path.AltDirectorySeparatorChar))
                            {
                                continue; // Пропускаем эталонное решение
                            }

                            byte[] encrypted = File.ReadAllBytes(file);
                            byte[] decrypted = TaskProtector.Decrypt(encrypted);

                            string originalName = relativePath.Substring(0, relativePath.Length - 4);

                            string targetPath = Path.Combine(newProjectPath, originalName);
                            Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                            File.WriteAllBytes(targetPath, decrypted);
                        }

                        // Открываем созданный проект
                        _projectManager.OpenProject(newProjectPath);
                        currentProjectPath = _projectManager.CurrentProjectPath;
                        LoadProjectTree(currentProjectPath);
                        ProcessAllProjectFiles(currentProjectPath);
                        _phpServer.StartServer(_phpPath, currentProjectPath);
                        StartMySqlServer();

                        LogAction($"Создан и открыт проект для задачи: {task.Title}", Brushes.Blue);
                    }
                }
            }
        }

        private void ResButton_Click(object sender, RoutedEventArgs e)
        {
            // Открываем меню по клику на кнопку
            ResolutionMenu.PlacementTarget = ResButton;
            ResolutionMenu.IsOpen = true;
        }

        private void ChangeRes_Click(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItem;
            if (item == null) return;

            string[] res = item.Tag.ToString().Split('x');
            _virtualWidth = double.Parse(res[0]);
            _virtualHeight = double.Parse(res[1]);

            ResButton.Content = (item.Header.ToString().Contains("Mobile") ? "📱 " : "💻 ") + item.Tag.ToString();

            UpdateTaskAspectRatio();
        }

        private void UpdateTaskAspectRatio()
        {
            if (webViewTask == null || TaskHostGrid == null) return;

            double panelWidth = TaskHostGrid.ActualWidth;
            if (panelWidth <= 0) panelWidth = 300;

            // Рассчитываем масштаб (ZoomFactor) на основе выбранного разрешения
            double zoom = panelWidth / _virtualWidth;

            // Настраиваем WebView: ширина фиксирована под панель, 
            // высота - Auto (чтобы заполнять доступное место в Grid Row)
            webViewTask.Width = panelWidth;
            webViewTask.Height = double.NaN;
            webViewTask.ZoomFactor = zoom;

            webViewTask.HorizontalAlignment = HorizontalAlignment.Stretch;
            webViewTask.VerticalAlignment = VerticalAlignment.Stretch;
        }

        private void PrepareTask(string sourceFolder)
        {
            CleanupTempTask();
            _tempTaskPath = Path.Combine(Path.GetTempPath(), "SiteBuilderTask_" + Guid.NewGuid().ToString());
            Directory.CreateDirectory(_tempTaskPath);

            string refFolder = Path.Combine(sourceFolder, ".reference");
            string folderToDecrypt = Directory.Exists(refFolder) ? refFolder : sourceFolder;
            var encFiles = Directory.GetFiles(folderToDecrypt, "*.enc", SearchOption.AllDirectories);

            if (encFiles.Length > 0)
            {
                foreach (var file in encFiles)
                {
                    byte[] encrypted = File.ReadAllBytes(file);
                    byte[] decrypted = TaskProtector.Decrypt(encrypted);

                    string relativePath = Path.GetRelativePath(folderToDecrypt, file);
                    string originalName = relativePath.Substring(0, relativePath.Length - 4);

                    string targetPath = Path.Combine(_tempTaskPath, originalName);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                    File.WriteAllBytes(targetPath, decrypted);
                }
            }
            else
            {
                CopyPlainProjectFiles(sourceFolder, _tempTaskPath);
            }

            _taskServer.StartServer(_phpPath, _tempTaskPath);
            webViewTask.Source = new Uri($"http://localhost:{_taskServer.Port}/index.php");
            UpdateTaskAspectRatio();
        }

        private static void CopyPlainProjectFiles(string sourceFolder, string destFolder)
        {
            foreach (var file in Directory.GetFiles(sourceFolder, "*.*", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(sourceFolder, file);
                if (relativePath.StartsWith(".reference", StringComparison.OrdinalIgnoreCase) ||
                    relativePath.Equals("task.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                string targetPath = Path.Combine(destFolder, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                File.Copy(file, targetPath, true);
            }
        }

        private void ExpandTask_Click(object sender, RoutedEventArgs e)
        {
            // Создаем окно на лету
            Window expandedWin = new Window
            {
                Title = "Эталонное решение (Просмотр)",
                Width = 1024,
                Height = 768,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            // Создаем новый WebView для этого окна
            var bigWebView = new Microsoft.Web.WebView2.Wpf.WebView2();
            bigWebView.Source = webViewTask.Source;
            expandedWin.Content = bigWebView;
            expandedWin.Show();
        }

        private void CleanupTempTask()
        {
            if (!string.IsNullOrEmpty(_tempTaskPath) && Directory.Exists(_tempTaskPath))
            {
                try { IOUtils.DeleteDirectoryRobust(_tempTaskPath); } catch { }
            }
        }

        private List<ValidationLogEntry> _allLogs = new List<ValidationLogEntry>();

        // 2. Метод для записи лога
        private void StartMySqlServer()
        {
            try
            {
                var settings = SettingsManager.Load();
                _mySqlServer.Port = settings.MySqlPort;
                string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlBinPath);
                string dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlDataPath);
                if (Directory.Exists(binPath))
                    _mySqlServer.StartServer(binPath, dataPath);
            }
            catch (Exception ex)
            {
                LogAction($"Предупреждение базы данных: {ex.Message}", Brushes.Orange);
            }
        }

        private void LogAction(string message, Brush color, string details = "")
        {
            string timestamp = DateTime.Now.ToString("HH:mm:ss");
            string cleanMsg = message.Replace("❌ ", "").Replace("✅ ", "").Replace("⚠️ ", "").Replace("🎉 ", "").Replace("ℹ️ ", "").Replace("📝 ", "").Replace("🎨 ", "").Replace("👁️ ", "").Replace("📏 ", "").Replace("🕹️ ", "").Replace("👉 ", "").Replace("🐘 ", "");

            _detailedLog.AppendLine($"[{timestamp}] {cleanMsg}");
            if (!string.IsNullOrEmpty(details)) _detailedLog.AppendLine($"      Детали: {details}");

            Dispatcher.Invoke(() =>
            {
                var entry = new ValidationLogEntry
                {
                    Timestamp = timestamp,
                    Message = message,
                    Color = color,
                    Details = details
                };

                _allLogs.Add(entry);
                ApplyFilter();

                if (_currentReport != null)
                {
                    string category = "Общее";
                    string msgLower = message.ToLower();

                    if (msgLower.Contains("dom") || msgLower.Contains("html") || msgLower.Contains("структура") || message.Contains("📏") || message.Contains("🏗️") || message.Contains("📝") || message.Contains("📐"))
                        category = "DOM";
                    else if (msgLower.Contains("css") || msgLower.Contains("стил") || msgLower.Contains("верстка") || message.Contains("🎨") || message.Contains("👁️"))
                        category = "CSS";
                    else if (msgLower.Contains("js") || msgLower.Contains("скрипт") || msgLower.Contains("behavior") || msgLower.Contains("поведение") || message.Contains("🕹️") || message.Contains("👉"))
                        category = "JS";
                    else if (msgLower.Contains("php") || message.Contains("🐘"))
                        category = "PHP";

                    string status = "✅";
                    if (message.Contains("❌")) { status = "❌"; _currentReport.FailedChecks++; }
                    else if (message.Contains("⚠️") || message.Contains("🎨") || message.Contains("📏") || message.Contains("📐") || message.Contains("👁️") || message.Contains("📝"))
                    {
                        status = "⚠️";
                        _currentReport.WarningChecks++;
                    }
                    else if (message.Contains("✅") || message.Contains("🎉") || message.Contains("Идеально")) { status = "✅"; _currentReport.PassedChecks++; }
                    else return; // Пропускаем системные сообщения

                    _currentReport.TotalChecks++;
                    _currentReport.Items.Add(new ReportItem
                    {
                        Category = category,
                        Message = message.Replace("❌ ", "").Replace("✅ ", "").Replace("⚠️ ", "").Replace("🎉 ", "")
                                        .Replace("🎨 ", "").Replace("📏 ", "").Replace("📐 ", "").Replace("👁️ ", "").Replace("📝 ", ""),
                        Status = status,
                        Details = details
                    });
                }

                if (ErrorList.Items.Count > 0)
                    ErrorList.ScrollIntoView(ErrorList.Items[0]);
            });
        }

        private void Filter_Checked(object sender, RoutedEventArgs e)
        {
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (ErrorList == null) return;

            IEnumerable<ValidationLogEntry> filtered = _allLogs;

            if (FilterErrors != null && FilterErrors.IsChecked == true)
                filtered = _allLogs.Where(x => x.IsError);
            else if (FilterSuccess != null && FilterSuccess.IsChecked == true)
                filtered = _allLogs.Where(x => x.IsSuccess);
            else if (FilterWarning != null && FilterWarning.IsChecked == true)
                filtered = _allLogs.Where(x => x.IsWarning);

            ErrorList.Items.Clear();
            // Показываем в обратном порядке (новые сверху)
            foreach (var item in filtered.AsEnumerable().Reverse())
                ErrorList.Items.Add(item);
        }

        private void ClearLog_Click(object sender, RoutedEventArgs e)
        {
            _allLogs.Clear();
            ErrorList.Items.Clear();
        }

        // 3. Очистка при закрытии (ВАЖНО!)
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            _phpServer.StopServer();
            _taskServer.StopServer();
            _adminerServer.StopServer();
            _mySqlServer.StopServer(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlBinPath));

            // Удаляем временную папку задачи
            if (!string.IsNullOrEmpty(_tempTaskPath) && Directory.Exists(_tempTaskPath))
            {
                try { IOUtils.DeleteDirectoryRobust(_tempTaskPath); } catch { }
            }
        }

        private void CheckSolution_Click()
        {

        }



        private async void InitializeWebView()
        {
            await webView.EnsureCoreWebView2Async(null);
            await webViewTask.EnsureCoreWebView2Async(null);
            await webViewDatabase.EnsureCoreWebView2Async(null);

            webView.CoreWebView2.WebMessageReceived += WebView_WebMessageReceived;
            webViewTask.CoreWebView2.WebMessageReceived += (s, e) => { }; // Просто чтобы было
            webViewDatabase.CoreWebView2.WebMessageReceived += (s, e) => { };

            webView.PreviewKeyDown += WebView_PreviewKeyDown;
            webView.PreviewKeyUp += WebView_PreviewKeyUp;

            // Настройка webViewTask
            webViewTask.CoreWebView2.Settings.IsZoomControlEnabled = false;
            webViewTask.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;

            // Настройка webViewDatabase
            webViewDatabase.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            webViewDatabase.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = true;
            webViewDatabase.CoreWebView2.NewWindowRequested += (s, e) =>
            {
                e.Handled = true;
                webViewDatabase.CoreWebView2.Navigate(e.Uri);
            };

            webView.SourceChanged += (s, e) => {
                if (webView.Visibility == Visibility.Visible)
                    AddressBar.Text = webView.Source?.ToString();
            };
            webViewDatabase.SourceChanged += (s, e) => {
                if (webViewDatabase.Visibility == Visibility.Visible)
                    AddressBar.Text = webViewDatabase.Source?.ToString();
            };

            // ПОДПИСКА на получение сообщений
            await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
    window.__hoverInspectorEnabled = false;
    window.__lastHover = null;

    function enableHoverInspector() {
        if (window.__hoverInspectorEnabled) return;
        window.__hoverInspectorEnabled = true;
        document.addEventListener('mousemove', __hoverMove);
    }

    function disableHoverInspector() {
        window.__hoverInspectorEnabled = false;
        if (window.__lastHover)
            window.__lastHover.style.outline = null;
        document.removeEventListener('mousemove', __hoverMove);
    }

    function __hoverMove(e) {
        if (!window.__hoverInspectorEnabled) return;
        
        if (window.__lastHover && window.__lastHover !== e.target) {
            window.__lastHover.style.outline = null;
        }
        if (e.target) {
            e.target.style.outline = '2px solid red';
            window.__lastHover = e.target;
        }
    }

    // Обработчик КЛИКА
    document.addEventListener('click', function(e){
        if (!window.__hoverInspectorEnabled) return;
        e.preventDefault(); e.stopPropagation();
    
        let el = e.target;
        
        // 1. ВРЕМЕННО УДАЛЯЕМ СТИЛЬ ИНСПЕКТОРА
        let tempOutline = el.style.outline; 
        el.style.outline = null; 
        
        let file = el.dataset.file || null; 
        let line = el.dataset.line ? parseInt(el.dataset.line) : -1;
    
        // 2. СБОР ТОЛЬКО МЕТАДАННЫХ
        let properties = {
            tag: el.tagName,
            id: el.id || '',
            class: el.className || '',
            // Инлайн-стили все еще нужны для панели 'Inline Стили'
            inlineStyleText: el.getAttribute('style') || ''
        };
        
        // 3. ВОССТАНОВЛЕНИЕ СТИЛЯ ИНСПЕКТОРА
        if (tempOutline) {
            el.style.outline = tempOutline;
        }

        // 4. ОТПРАВКА СООБЩЕНИЯ
        // Отправляем только те данные, которые нужны C# для его логики парсинга
        window.chrome.webview.postMessage(JSON.stringify({
            type: 'elementPicked',
            tag: el.tagName,
            file: file,
            line: line,
            properties: properties,
            // Передаем инлайн-стили как строку, чтобы C# мог их разобрать
            inlineStyles: properties.inlineStyleText
        }));
    }, true);
");

            // Настройка обработки новых окон и настроек
            webView.CoreWebView2.NewWindowRequested += (s, e) =>
            {
                e.Handled = true; // Запрещаем открытие нового окна
                webView.CoreWebView2.Navigate(e.Uri); // Открываем в том же WebView
            };

            webView.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = true;
            webView.CoreWebView2.Settings.IsStatusBarEnabled = true;
            webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            webView.CoreWebView2.Settings.IsBuiltInErrorPageEnabled = true;
            webView.CoreWebView2.Settings.AreHostObjectsAllowed = true;
        }



        // MainWindow.xaml.cs

        /// <summary>
        /// Разбирает строку инлайн-стилей и вызывает DisplayElementStyles.
        /// </summary>
        private void ParseAndDisplayInlineStyles(string inlineStylesText)
        {
            var stylesDict = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(inlineStylesText))
            {
                DisplayElementStyles(stylesDict); // Передаем пустой словарь
                return;
            }

            // Разбиваем строку по точкам с запятой (;)
            var pairs = inlineStylesText.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var pair in pairs)
            {
                // Разбиваем пару по двоеточию (:)
                var parts = pair.Split(new char[] { ':' }, 2);
                if (parts.Length == 2)
                {
                    string name = parts[0].Trim();
                    string value = parts[1].Trim();
                    if (!string.IsNullOrEmpty(name))
                    {
                        stylesDict[name] = value;
                    }
                }
            }

            DisplayElementStyles(stylesDict);
        }

        /// <summary>
        /// Динамически отображает редактируемые инлайн-стили. (ОБНОВЛЕННЫЙ метод для словаря)
        /// </summary>
        private void DisplayElementStyles(Dictionary<string, string> styles)
        {
            DynamicInlineStylesPanel.Children.Clear();

            if (styles.Count == 0)
            {
                DynamicInlineStylesPanel.Children.Add(new TextBlock { Text = "Нет инлайн стилей." });
                return;
            }

            foreach (var property in styles)
            {
                StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };

                TextBox propName = new TextBox
                {
                    Text = property.Key, // <-- Используем Key
                    Width = 120,
                    IsReadOnly = true,
                    Background = System.Windows.Media.Brushes.Transparent
                };

                TextBox propValue = new TextBox
                {
                    Text = property.Value, // <-- Используем Value
                    Width = 150,
                    Margin = new Thickness(5, 0, 0, 0)
                };

                propValue.LostFocus += InlineStyleValue_LostFocus;

                styleRow.Children.Add(propName);
                styleRow.Children.Add(propValue);
                DynamicInlineStylesPanel.Children.Add(styleRow);
            }
        }

        private void ElementProperty_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(currentTargetFile) || currentTargetLine <= 0)
            {
                // Нечего модифицировать, элемент не выбран корректно
                return;
            }

            // Получаем текущее содержимое редактора
            string newContent = codeEditor.Text;

            // Разбиваем на строки
            string[] lines = newContent.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            // Проверяем, что целевая строка существует
            if (currentTargetLine > lines.Length) return;

            // Целевая строка для модификации (индексация с 0)
            int lineIndex = currentTargetLine - 1;
            string targetLineContent = lines[lineIndex];

            // --- ЛОГИКА МОДИФИКАЦИИ СТРОКИ ---

            // 1. Получаем новые значения из UI
            string newId = ElementId.Text.Trim();
            string newClass = ElementClass.Text.Trim();

            string updatedLine = targetLineContent;

            // 2. МОДИФИКАЦИЯ ID: Замена или добавление атрибута id="..."
            // Ищем старый id="..." или id='...' и заменяем его
            updatedLine = System.Text.RegularExpressions.Regex.Replace(
                updatedLine,
                @"\s+id=[""'].*?[""']", // Ищем: [пробел] id="любой_текст"
                "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );
            if (!string.IsNullOrEmpty(newId))
            {
                // Вставляем новый id перед закрывающим > или перед data-file/data-line
                updatedLine = System.Text.RegularExpressions.Regex.Replace(
                    updatedLine,
                    @"(<\w+[^>]*)", // Захватываем начало тега
                    $"$1 id=\"{newId}\"", // Вставляем id
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase
                );
            }

            // 3. МОДИФИКАЦИЯ CLASS: Замена или добавление атрибута class="..."
            // Ищем старый class="...
            updatedLine = System.Text.RegularExpressions.Regex.Replace(
                updatedLine,
                @"\s+class=[""'].*?[""']", // Ищем: [пробел] class="любой_текст"
                "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase
            );
            if (!string.IsNullOrEmpty(newClass))
            {
                // Вставляем новый class
                updatedLine = System.Text.RegularExpressions.Regex.Replace(
                    updatedLine,
                    @"(<\w+[^>]*)",
                    $"$1 class=\"{newClass}\"",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase
                );
            }

            // 4. Обновляем строку и весь редактор
            lines[lineIndex] = updatedLine;

            codeEditor.Text = string.Join(Environment.NewLine, lines);

            // Принудительно запускаем сохранение файла с новой разметкой (CTRL+S)
            SaveCurrentFile();
        }

        // MainWindow.xaml.cs

        private void WebView_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string jsonMessage = e.WebMessageAsJson;
            JsonElement root;

            try
            {
                // 1. Очистка JSON от кавычек (стандартная процедура для WebView2)
                if (jsonMessage.StartsWith("\"") && jsonMessage.EndsWith("\""))
                {
                    jsonMessage = jsonMessage.Substring(1, jsonMessage.Length - 2)
                                             .Replace("\\\"", "\"")
                                             .Replace("\\\\", "\\");
                }

                using (JsonDocument doc = JsonDocument.Parse(jsonMessage))
                {
                    root = doc.RootElement.Clone();
                }

                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var typeProp))
                {
                    string type = typeProp.GetString();

                    if (type == "elementPicked")
                    {
                        // Функция-помощник для безопасного извлечения данных
                        string GetSafeString(JsonElement parent, string propName)
                        {
                            if (parent.TryGetProperty(propName, out var prop))
                            {
                                if (prop.ValueKind == JsonValueKind.String) return prop.GetString();
                                if (prop.ValueKind == JsonValueKind.Null) return null;
                                return prop.GetRawText();
                            }
                            return null;
                        }

                        string html = GetSafeString(root, "html");
                        string file = GetSafeString(root, "file");

                        // Парсим номер строки
                        int line = -1;
                        if (root.TryGetProperty("line", out var l))
                        {
                            if (l.ValueKind == JsonValueKind.Number) line = l.GetInt32();
                            else if (l.ValueKind == JsonValueKind.String && int.TryParse(l.GetString(), out int pNum)) line = pNum;
                        }

                        string targetFile = file;
                        int targetLine = line;

                        // Получаем данные для инспектора свойств (Боковая панель)
                        JsonElement propertiesElement = root.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;

                        // Получаем инлайновые стили
                        string inlineStylesText = "";
                        if (root.TryGetProperty("inlineStyles", out var s))
                        {
                            inlineStylesText = s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText();
                        }

                        // Сохраняем глобальный контекст для последующего редактирования свойств
                        currentTargetLine = targetLine;
                        currentTargetTag = (propertiesElement.ValueKind != JsonValueKind.Undefined && propertiesElement.TryGetProperty("tag", out var tagProp))
                                            ? tagProp.GetString() : "";

                        // --- ОБНОВЛЯЕМ ПАНЕЛИ ИНСПЕКТОРА (Свойства и CSS) ---
                        DisplayElementProperties(propertiesElement);
                        ParseAndDisplayInlineStyles(inlineStylesText);
                        ProcessElementCssData(propertiesElement);

                        // Fallback поиск файла, если путь не пришел напрямую
                        if (string.IsNullOrEmpty(targetFile) || targetLine <= 0)
                        {
                            var result = FindHtmlInProject(html, currentProjectPath);
                            if (result.HasValue)
                            {
                                targetFile = result.Value.filePath;
                                targetLine = result.Value.lineNumber;
                            }
                        }

                        // --- ЛОГИКА ОТКРЫТИЯ РЕДАКТОРА ---
                        if (!string.IsNullOrEmpty(targetFile) && File.Exists(targetFile))
                        {
                            // 1. Вызываем вашу универсальную функцию (открывает файл и выделяет в дереве)
                            OpenEditorFile(targetFile);

                            // 2. Переходим к конкретной строке в коде
                            if (targetLine > 0 && targetLine <= codeEditor.Document.LineCount)
                            {
                                var documentLine = codeEditor.Document.GetLineByNumber(targetLine);
                                codeEditor.ScrollToLine(targetLine);
                                codeEditor.Select(documentLine.Offset, documentLine.Length);
                            }

                            // 3. Ставим фокус в редактор для удобства
                            codeEditor.Focus();
                        }

                        // Выключаем режим инспектора после выбора элемента
                        DisableInspectorMode();
                    }
                }
            }
            catch (Exception ex)
            {
                // В случае ошибки выводим сообщение (можно заменить на логирование)
                System.Diagnostics.Debug.WriteLine($"Ошибка обработки сообщения инспектора: {ex.Message}");
            }
        }

        /// <summary>
        /// Преобразует относительный URL CSS-файла в абсолютный локальный путь.
        /// </summary>
        private string ResolveCssUrlToLocalPath(string url)
        {
            // *** ИСПРАВЛЕНИЕ 1: Игнорируем внешние ссылки ***
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("//", StringComparison.OrdinalIgnoreCase)) // Протокол-агностичные ссылки
            {
                return null; // Пропускаем внешние файлы
            }
            // **********************************************

            // Очистка и нормализация URL: удаляем Query String (напр., ?v=1.0)
            if (url.Contains('?'))
            {
                url = url.Substring(0, url.IndexOf('?'));
            }

            // URLы, начинающиеся с '/', считаются относительными от корня проекта
            if (url.StartsWith("/") || url.StartsWith("\\"))
            {
                url = url.TrimStart('/', '\\');
            }

            // Проверка, что currentProjectPath установлен
            if (string.IsNullOrEmpty(currentProjectPath))
            {
                return null; // Невозможно разрешить путь без корневой папки проекта
            }

            // Комбинируем путь проекта и относительный URL
            string localPath = System.IO.Path.Combine(currentProjectPath, url);

            // Нормализация пути (на случай использования слэшей) и проверка существования
            localPath = System.IO.Path.GetFullPath(localPath);

            return File.Exists(localPath) ? localPath : null;
        }


        /// <summary>
        /// Сканирует код в codeEditor (HTML/PHP) и извлекает локальные пути к подключенным CSS-файлам.
        /// </summary>
        /// <returns>Список локальных путей к CSS файлам.</returns>
        private List<string> GetLinkedCssFilePaths()
        {
            var linkedFiles = new List<string>();
            // Убедимся, что открыт файл и задан путь проекта
            if (string.IsNullOrEmpty(codeEditor.Text) || string.IsNullOrEmpty(currentProjectPath))
            {
                return linkedFiles;
            }

            // Используем Regex для поиска тегов <link rel="stylesheet"...>
            var matches = System.Text.RegularExpressions.Regex.Matches(
                codeEditor.Text,
                "<link[^>]*?rel\\s*=\\s*['\"]stylesheet['\"][^>]*?href\\s*=\\s*['\"]([^'\"]*)['\"][^>]*>",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
            );

            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                string url = match.Groups[1].Value;
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    // Пропускаем внешние ссылки
                    continue;
                }

                // Комбинируем путь проекта и относительный URL
                string localPath = System.IO.Path.Combine(currentProjectPath, url);
                // Нормализация пути (на случай использования слэшей) и проверка существования
                localPath = System.IO.Path.GetFullPath(localPath);

                if (File.Exists(localPath) && !linkedFiles.Contains(localPath))
                {
                    linkedFiles.Add(localPath);
                }
            }

            return linkedFiles;
        }

        // MainWindow.xaml.cs

        /// <summary>
        /// Основной метод для поиска, парсинга и отображения внешних CSS-правил.
        /// Теперь включает fallback на сканирование всего проекта, если не найдено <link> тегов.
        /// </summary>
        private void ProcessElementCssData(JsonElement propertiesElement)
        {
            // Очистка панели
            DynamicInlineStylesPanel.Children.Clear();

            // Получаем свойства элемента
            string tag = propertiesElement.TryGetProperty("tag", out var t) ? t.GetString() : "";
            string id = propertiesElement.TryGetProperty("id", out var i) ? i.GetString() : "";
            string classes = propertiesElement.TryGetProperty("class", out var c) ? c.GetString() : "";

            // 1. Попытка найти CSS-файлы через <link> в открытом HTML
            List<string> cssFiles = GetLinkedCssFilePaths();

            // 2. Fallback: Если не нашли через <link> (или через @import), сканируем весь проект
            if (cssFiles == null || cssFiles.Count == 0)
            {
                // Только если мы находимся в режиме отладки, покажем сообщение
                if (System.Diagnostics.Debugger.IsAttached)
                {
                    //MessageBox.Show("Не найдено CSS-файлов через <link>. Начинаем сканирование всего проекта.",
                    //                "Fallback: Поиск CSS",
                    //                MessageBoxButton.OK, MessageBoxImage.Information);
                }

                cssFiles = ScanProjectForCssFiles(currentProjectPath);
            }

            // 3. Парсим все правила из найденных файлов
            var allCssRules = new List<CssRule>();
            foreach (var filePath in cssFiles)
            {
                try
                {
                    // Здесь будет вызван ParseCssFile с диагностическим выводом
                    allCssRules.AddRange(ParseCssFile(filePath));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Ошибка парсинга CSS-файла {filePath}: {ex.Message}");
                }
            }

            int totalRules = allCssRules.Count;

            // 4. Находим правила, которые потенциально соответствуют элементу
            List<CssRule> matchingRules = FindMatchingCssRules(tag, id, classes, allCssRules);

            //        MessageBox.Show(
            //    $"--- Результат Фильтрации ---\n" +
            //    $"Элемент: <{tag}>, ID: '{id}', Class: '{classes}'\n" +
            //    $"Запарсено всего правил: {totalRules}\n" +
            //    $"Найдено совпадений: {matchingRules.Count}",
            //    "Отладка CSS-сопоставления",
            //    MessageBoxButton.OK, MessageBoxImage.Information
            //);

            // 5. Отображаем найденные правила
            DisplayAppliedCssRules(matchingRules);
        }

        private List<string> ScanProjectForCssFiles(string projectPath)
        {
            var cssFiles = new List<string>();

            if (string.IsNullOrEmpty(projectPath) || !Directory.Exists(projectPath))
            {
                return cssFiles;
            }

            try
            {
                // 1. Находим все CSS-файлы в текущей папке
                cssFiles.AddRange(Directory.GetFiles(projectPath, "*.css", SearchOption.TopDirectoryOnly));

                // 2. Рекурсивно обрабатываем все подпапки
                foreach (var subDir in Directory.GetDirectories(projectPath))
                {
                    // Игнорируем скрытые папки или папки с ресурсами (по желанию, для ускорения)
                    // if (new DirectoryInfo(subDir).Attributes.HasFlag(FileAttributes.Hidden)) continue;

                    // Рекурсивный вызов
                    cssFiles.AddRange(ScanProjectForCssFiles(subDir));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Ошибка при сканировании папки {projectPath}: {ex.Message}");
            }

            // --- ДИАГНОСТИКА: Результат сканирования ---
            //if (cssFiles.Count > 0)
            //{
            //    MessageBox.Show(
            //        $"УСПЕХ FALLBACK: Сканирование проекта нашло {cssFiles.Count} CSS-файлов.",
            //        "Результат сканирования",
            //        MessageBoxButton.OK, MessageBoxImage.Information
            //    );
            //}
            // ------------------------------------------

            return cssFiles;
        }

        // MainWindow.xaml.cs

        /// <summary>
        /// Динамически отображает список примененных CSS-правил (из внешних файлов).
        /// </summary>
        private void DisplayAppliedCssRules(List<CssRule> rules)
        {
            // Убедитесь, что у вас есть элемент с x:Name="DynamicAppliedRulesPanel" в XAML
            DynamicInlineStylesPanel.Children.Clear();

            if (rules.Count == 0)
            {
                DynamicInlineStylesPanel.Children.Add(new TextBlock { Text = "Не найдено применимых правил." });
                return;
            }

            foreach (var rule in rules)
            {
                // 1. Заголовок правила (Селектор и источник)
                StackPanel headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                TextBlock header = new TextBlock
                {
                    Text = $"{rule.Selector} ({Path.GetFileName(rule.FilePath)}:{rule.StartLine})",
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.Orange,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerPanel.Children.Add(header);

                // ... (Кнопка "Открыть файл" здесь, если нужна) ...

                DynamicInlineStylesPanel.Children.Add(headerPanel);

                // 2. Вложенный контейнер для списка свойств внутри правила
                StackPanel stylesContainer = new StackPanel { Margin = new Thickness(10, 2, 0, 0) };

                // Добавляем существующие свойства
                // .ToList() используется для того, чтобы избежать ошибок модификации коллекции во время итерации
                foreach (var property in rule.Properties.ToList())
                {
                    stylesContainer.Children.Add(CreatePropertyRow(rule, property.Key, property.Value));
                }

                // 3. Кнопка "Добавить свойство" для данного правила
                Button addPropButton = new Button
                {
                    Content = "+ Добавить свойство",
                    Tag = rule, // Привязываем правило, чтобы знать, куда вставлять
                    Margin = new Thickness(0, 5, 0, 0),
                    Padding = new Thickness(5, 1, 5, 1),
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                addPropButton.Click += AddNewProperty_Click;

                stylesContainer.Children.Add(addPropButton);
                DynamicInlineStylesPanel.Children.Add(stylesContainer);
            }
        }

        private StackPanel CreatePropertyRow(CssRule rule, string propName, string propValue)
        {
            // Tag указывает, какому правилу принадлежит строка (для CssPropertyName_LostFocus)
            StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal, Tag = rule };

            // 1. Имя свойства (для редактирования)
            TextBox propNameBox = new TextBox
            {
                Text = propName,
                Width = 120,
                Foreground = System.Windows.Media.Brushes.Black,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Tag = rule // Храним правило
            };
            propNameBox.LostFocus += CssPropertyName_LostFocus;

            // Разделитель
            TextBlock separator = new TextBlock
            {
                Text = ":",
                Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(2, 0, 5, 0)
            };

            // 2. Значение свойства (для редактирования)
            TextBox propValueBox = new TextBox
            {
                Text = propValue,
                Width = 150,
                Foreground = System.Windows.Media.Brushes.Black,
                Background = System.Windows.Media.Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Tag = propNameBox // Tag указывает на TextBox с именем свойства
            };
            propValueBox.LostFocus += CssRuleValue_LostFocus;

            styleRow.Children.Add(propNameBox);
            styleRow.Children.Add(separator);
            styleRow.Children.Add(propValueBox);

            return styleRow;
        }

        private void AddNewProperty_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            CssRule rule = button?.Tag as CssRule;
            if (rule == null) return;

            // Создаем новую пустую строку (key: value)
            StackPanel newRow = CreatePropertyRow(rule, "", "");

            // Находим родительский контейнер (stylesContainer)
            StackPanel stylesContainer = button.Parent as StackPanel;
            if (stylesContainer == null) return;

            // Вставляем новый элемент перед кнопкой "Добавить свойство"
            int buttonIndex = stylesContainer.Children.IndexOf(button);
            stylesContainer.Children.Insert(buttonIndex, newRow);

            // Устанавливаем фокус на имя свойства для немедленного ввода
            if (newRow.Children.OfType<TextBox>().FirstOrDefault() is TextBox propNameBox)
            {
                propNameBox.Focus();
            }
        }

        private async void CssPropertyName_LostFocus(object sender, RoutedEventArgs e)
        {
            TextBox nameBox = sender as TextBox;
            if (nameBox == null) return;

            // Извлекаем правило, привязанное к этому полю
            CssRule rule = nameBox.Tag as CssRule;
            if (rule == null) return;

            StackPanel parentRow = nameBox.Parent as StackPanel;
            // Находим второе текстовое поле (значение) в этой же строке
            TextBox valueBox = parentRow?.Children.OfType<TextBox>().LastOrDefault();
            if (valueBox == null) return;

            string newPropName = CleanCssKey(nameBox.Text);
            string currentValue = valueBox.Text.Trim();

            // Пытаемся достать старое имя из Tag значения (мы сохраняем его там при отрисовке или после правки)
            string oldPropName = valueBox.Uid; // Используем Uid как временное хранилище старого ключа

            // --- ЛОГИКА УДАЛЕНИЯ (Если имя стало пустым) ---
            if (string.IsNullOrEmpty(newPropName))
            {
                if (!string.IsNullOrEmpty(oldPropName) && rule.Properties.ContainsKey(oldPropName))
                {
                    if (await RemoveCssProperty(rule, oldPropName, rule.Properties[oldPropName]))
                    {
                        rule.Properties.Remove(oldPropName);
                        (parentRow.Parent as StackPanel)?.Children.Remove(parentRow);
                        webView.Reload(); // Обновляем предпросмотр
                    }
                }
                else
                {
                    // Если это было новое пустое поле, просто убираем строку из интерфейса
                    (parentRow.Parent as StackPanel)?.Children.Remove(parentRow);
                }
                return;
            }

            // --- ЛОГИКА ПЕРЕИМЕНОВАНИЯ (Если имя изменилось) ---
            if (!string.IsNullOrEmpty(oldPropName) && newPropName != oldPropName && rule.Properties.ContainsKey(oldPropName))
            {
                if (await RenameCssProperty(rule, oldPropName, newPropName, currentValue, currentValue))
                {
                    rule.Properties.Remove(oldPropName);
                    rule.Properties[newPropName] = currentValue;
                    valueBox.Uid = newPropName; // Обновляем "старое" имя на новое для следующих правок
                    webView.Reload();
                }
            }
        }

        /// <summary>
        /// Отображает найденные и примененные CSS-правила в AppliedRulesPanel.
        /// </summary>
        private void DisplayMatchedCssRules(List<CssRule> rules)
        {
            AppliedRulesPanel.Children.Clear();

            if (rules.Count == 0)
            {
                AppliedRulesPanel.Children.Add(new TextBlock { Text = "Не найдено примененных правил в локальных CSS-файлах." });
                return;
            }

            foreach (var rule in rules)
            {
                // Панель для заголовка и кнопки
                StackPanel headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

                // Селектор и источник (файл:строка)
                TextBlock header = new TextBlock
                {
                    Text = $"{rule.Selector} ({Path.GetFileName(rule.FilePath)}:{rule.StartLine})",
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.Orange,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerPanel.Children.Add(header);

                // Кнопка для открытия файла CSS в редакторе
                Button openFileButton = new Button
                {
                    Content = "Открыть файл",
                    // Храним в Tag объект для удобства
                    Tag = rule,
                    Margin = new Thickness(10, 0, 0, 0),
                    Padding = new Thickness(5, 1, 5, 1),
                };
                openFileButton.Click += OpenCssRuleFile_Click;
                headerPanel.Children.Add(openFileButton);

                AppliedRulesPanel.Children.Add(headerPanel);

                // Вложенный контейнер для списка стилей внутри правила
                StackPanel stylesContainer = new StackPanel { Margin = new Thickness(10, 2, 0, 0) };

                foreach (var prop in rule.Properties)
                {
                    // Здесь мы создаем поля для редактирования
                    stylesContainer.Children.Add(CreateCssPropertyRow(rule, prop.Key, prop.Value));
                }

                AppliedRulesPanel.Children.Add(stylesContainer);
            }
        }


        // 1. ПЕРЕИМЕНОВАНИЕ СВОЙСТВА (Имя или Имя+Значение)
        private async Task<bool> RenameCssProperty(CssRule rule, string oldPropName, string newPropName, string oldValue, string newValue)
        {
            try
            {
                string cssContent = File.ReadAllText(rule.FilePath);
                // Вырезаем блок текста конкретного правила
                string ruleText = cssContent.Substring(rule.StartOffset, rule.Length);

                // Ищем строку свойства (учитываем возможные пробелы и отсутствие/наличие ;)
                var regex = new System.Text.RegularExpressions.Regex(
                    $@"{Regex.Escape(oldPropName)}\s*:\s*{Regex.Escape(oldValue)}\s*;?",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase
                );

                string newPropLine = $"{newPropName}: {newValue};";
                string updatedRuleText = regex.Replace(ruleText, newPropLine, 1);

                // Обновляем весь файл
                string newFileContent = cssContent.Remove(rule.StartOffset, rule.Length).Insert(rule.StartOffset, updatedRuleText);
                File.WriteAllText(rule.FilePath, newFileContent);

                // Обновляем FullText правила для последующих правок без перезапуска
                rule.FullText = updatedRuleText;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при переименовании: {ex.Message}");
                return false;
            }
        }

        // 2. УДАЛЕНИЕ СВОЙСТВА
        private async Task<bool> RemoveCssProperty(CssRule rule, string oldPropName, string oldValue)
        {
            try
            {
                string cssContent = File.ReadAllText(rule.FilePath);
                string ruleText = cssContent.Substring(rule.StartOffset, rule.Length);

                // Ищем свойство и удаляем его вместе с переносом строки, если он есть
                var regex = new System.Text.RegularExpressions.Regex(
                    $@"\s*{Regex.Escape(oldPropName)}\s*:\s*{Regex.Escape(oldValue)}\s*;?\s*",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase
                );

                string updatedRuleText = regex.Replace(ruleText, "", 1);

                string newFileContent = cssContent.Remove(rule.StartOffset, rule.Length).Insert(rule.StartOffset, updatedRuleText);
                File.WriteAllText(rule.FilePath, newFileContent);

                rule.FullText = updatedRuleText;
                rule.Length = updatedRuleText.Length; // Важно обновить длину!
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при удалении: {ex.Message}");
                return false;
            }
        }

        // 3. ДОБАВЛЕНИЕ НОВОГО СВОЙСТВА
        private async Task<bool> AddCssProperty(CssRule rule, string newPropName, string newValue)
        {
            try
            {
                string cssContent = File.ReadAllText(rule.FilePath);
                string ruleText = cssContent.Substring(rule.StartOffset, rule.Length);

                // Находим последнюю закрывающую фигурную скобку
                int lastBraceIndex = ruleText.LastIndexOf('}');
                if (lastBraceIndex == -1) return false;

                // Формируем новую строку (с отступом для красоты)
                string newProperty = $"\n    {newPropName}: {newValue};";

                // Вставляем перед '}'
                string updatedRuleText = ruleText.Insert(lastBraceIndex, newProperty);

                string newFileContent = cssContent.Remove(rule.StartOffset, rule.Length).Insert(rule.StartOffset, updatedRuleText);
                File.WriteAllText(rule.FilePath, newFileContent);

                rule.FullText = updatedRuleText;
                rule.Length = updatedRuleText.Length;
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка при добавлении: {ex.Message}");
                return false;
            }
        }

        // 4. ОБНОВЛЕНИЕ ЗНАЧЕНИЯ (стандартное изменение)
        private async Task<bool> UpdateCssProperty(CssRule rule, string propName, string oldValue, string newValue)
        {
            // По сути это то же самое, что Rename, но имя свойства остается прежним
            return await RenameCssProperty(rule, propName, propName, oldValue, newValue);
        }

        /// <summary>
        /// Создает строку с полем ввода для редактирования CSS-свойства.
        /// </summary>
        private StackPanel CreateCssPropertyRow(CssRule rule, string name, string value)
        {
            StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal };

            // Имя свойства (для чтения, не редактируется)
            styleRow.Children.Add(new TextBlock
            {
                Text = name + ":",
                Width = 120,
                Foreground = System.Windows.Media.Brushes.White
            });

            // Значение свойства (для редактирования)
            TextBox valueBox = new TextBox
            {
                Text = value,
                Width = 150,
                Margin = new Thickness(5, 0, 0, 0),
                // Временное хранение контекста для редактирования
                Tag = rule // Передаем объект CssRule в Tag для доступа в обработчике LostFocus
            };

            valueBox.LostFocus += CssRuleValue_LostFocus;

            styleRow.Children.Add(valueBox);
            return styleRow;
        }

        private async void CssRuleValue_LostFocus(object sender, RoutedEventArgs e)
        {
            TextBox valueBox = sender as TextBox;
            if (valueBox == null) return;

            // Мы связали valueBox с nameBox через Tag в методе CreatePropertyRow
            TextBox nameBox = valueBox.Tag as TextBox;
            if (nameBox == null) return;

            CssRule rule = nameBox.Tag as CssRule;
            if (rule == null) return;

            string propName = CleanCssKey(nameBox.Text);
            string newValue = valueBox.Text.Trim();

            if (string.IsNullOrEmpty(propName)) return;

            // Проверяем, есть ли такое свойство уже в словаре
            if (rule.Properties.TryGetValue(propName, out string oldValue))
            {
                // --- ОБНОВЛЕНИЕ ЗНАЧЕНИЯ ---
                if (oldValue != newValue)
                {
                    if (await UpdateCssProperty(rule, propName, oldValue, newValue))
                    {
                        rule.Properties[propName] = newValue;
                        webView.Reload();
                    }
                }
            }
            else
            {
                // --- ДОБАВЛЕНИЕ НОВОГО СВОЙСТВА ---
                if (!string.IsNullOrEmpty(newValue))
                {
                    if (await AddCssProperty(rule, propName, newValue))
                    {
                        rule.Properties.Add(propName, newValue);
                        valueBox.Uid = propName; // Сохраняем имя ключа в Uid для переименования в будущем
                        webView.Reload();
                    }
                }
            }
        }


        /// <summary>
        /// Обработчик нажатия на кнопку "Открыть файл" для CSS-правила.
        /// </summary>
        private void OpenCssRuleFile_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button == null) return;

            CssRule rule = button.Tag as CssRule;
            if (rule == null) return;

            string localPath = rule.FilePath;

            //if (File.Exists(localPath))
            //{
            //    // Здесь должен быть вызов вашего метода открытия файла и прокрутки до строки rule.StartLine
            //    // OpenFileInEditor(localPath, rule.StartLine); 
            //    MessageBox.Show($"Открытие файла CSS: {localPath}, строка {rule.StartLine}");
            //}
            //else
            //{
            //    MessageBox.Show($"Файл CSS не найден: {localPath}");
            //}
        }

        // MainWindow.xaml.cs

        /// <summary>
        /// Простой парсер CSS, извлекающий селекторы, свойства и позицию в файле.
        /// Включен диагностический вывод для отладки.
        /// </summary>
        private List<CssRule> ParseCssFile(string filePath)
        {
            var rules = new List<CssRule>();
            if (!File.Exists(filePath))
            {
                return rules;
            }

            // --- ДИАГНОСТИКА 1: Начало парсинга файла ---
            //MessageBox.Show($"Попытка парсинга файла:\n{filePath}", "Начало парсинга CSS", MessageBoxButton.OK, MessageBoxImage.Information);
            // ---------------------------------------------

            string cssContent = File.ReadAllText(filePath);
            int currentLine = 1;

            // Регулярное выражение для поиска CSS-правил: Селектор { ... }
            var ruleRegex = new System.Text.RegularExpressions.Regex(
                @"(?<selector>[^{]+?)\s*{\s*(?<content>[^}]+)\s*}",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
            );

            var matches = ruleRegex.Matches(cssContent);
            int rulesCount = 0;

            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                rulesCount++;
                string selector = match.Groups["selector"].Value.Trim();
                string content = match.Groups["content"].Value.Trim();
                int startOffset = match.Index;
                int length = match.Length;

                // Определяем строку начала правила
                currentLine = 1 + cssContent.Substring(0, startOffset).Count(c => c == '\n');

                var rule = new CssRule
                {
                    Selector = selector.Replace(Environment.NewLine, " ").Trim(),
                    FilePath = filePath,
                    StartLine = currentLine,
                    StartOffset = startOffset,
                    Length = length,
                    FullText = match.Value,
                    Properties = new Dictionary<string, string>()
                };

                // Парсинг свойств внутри блока content (property: value;)
                // ИСПРАВЛЕНИЕ REGEX: Точка с запятой (;) теперь опциональна (добавлен ;?)
                // Также добавлен [^;}]+ для значения, чтобы оно не включало ; или }
                var propertyRegex = new System.Text.RegularExpressions.Regex(
                    @"(?<property>[^:]+):\s*(?<value>[^;}]+);?",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                );

                var propMatches = propertyRegex.Matches(content);

                // --- ДИАГНОСТИКА 2: Накопление информации о свойствах ---
                string debugOutput = $"[Правило {rulesCount}] Селектор: {rule.Selector}\n" +
                                     $"Полный текст правила:\n{rule.FullText}\n\n" +
                                     $"--- Парсинг свойств ({propMatches.Count} совпадений) ---\n";
                // --------------------------------------------------------

                foreach (System.Text.RegularExpressions.Match propMatch in propMatches)
                {
                    string rawPropName = propMatch.Groups["property"].Value;
                    string rawPropValue = propMatch.Groups["value"].Value;

                    // Применяем агрессивную очистку к ключу
                    string propName = CleanCssKey(rawPropName);
                    // Значение очищаем только от внешних пробелов
                    string propValue = rawPropValue.Trim();

                    if (!string.IsNullOrEmpty(propName) && !string.IsNullOrEmpty(propValue))
                    {
                        if (!rule.Properties.ContainsKey(propName))
                        {
                            rule.Properties.Add(propName, propValue);

                            // --- ДИАГНОСТИКА 3: Успешно добавленное свойство ---
                            debugOutput += $"[OK] Добавлено: '{propName}' (Дл: {propName.Length}) -> '{propValue}'\n";
                            // ----------------------------------------------------
                        }
                        else
                        {
                            // --- ДИАГНОСТИКА: Дубликат ---
                            debugOutput += $"[SKIP] Дубликат ключа: '{propName}'\n";
                        }
                    }
                    else
                    {
                        // --- ДИАГНОСТИКА: Неудачное свойство ---
                        debugOutput += $"[FAIL] Имя: '{rawPropName}'->'{propName}', Значение: '{rawPropValue}'->'{propValue}' (Пустое)\n";
                    }
                }

                // --- ДИАГНОСТИКА 4: Вывод всего правила ---
                //MessageBox.Show(debugOutput, $"Результат парсинга правила {rulesCount} ({Path.GetFileName(filePath)})", MessageBoxButton.OK, MessageBoxImage.Information);
                // ------------------------------------------

                if (rule.Properties.Any())
                {
                    rules.Add(rule);
                }
            }

            return rules;
        }

        private void DisplayAppliedRules(JsonElement rulesElement)
        {
            AppliedRulesPanel.Children.Clear();

            if (rulesElement.ValueKind != JsonValueKind.Array || rulesElement.EnumerateArray().Count() == 0)
            {
                AppliedRulesPanel.Children.Add(new TextBlock { Text = "Нет примененных правил из CSS-файлов." });
                return;
            }

            foreach (var rule in rulesElement.EnumerateArray())
            {
                string selector = rule.GetProperty("selector").GetString();
                string href = rule.GetProperty("href").GetString();
                string fileName = System.IO.Path.GetFileName(href);

                // Панель для заголовка и кнопки
                StackPanel headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };

                // Заголовок (селектор и источник)
                TextBlock header = new TextBlock
                {
                    Text = $"{selector} ({fileName})",
                    FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.Orange,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headerPanel.Children.Add(header);

                // Кнопка для открытия файла CSS в редакторе
                Button openFileButton = new Button
                {
                    Content = "Открыть файл",
                    Tag = href, // Храним путь или URL здесь
                    Margin = new Thickness(10, 0, 0, 0),
                    Padding = new Thickness(5, 1, 5, 1),
                };
                openFileButton.Click += OpenCssFile_Click;
                headerPanel.Children.Add(openFileButton);

                AppliedRulesPanel.Children.Add(headerPanel);

                // Вложенный контейнер для списка стилей внутри правила
                StackPanel stylesContainer = new StackPanel { Margin = new Thickness(10, 2, 0, 0) };
                JsonElement ruleStyles = rule.GetProperty("styles");

                if (ruleStyles.ValueKind == JsonValueKind.Object)
                {
                    foreach (var style in ruleStyles.EnumerateObject())
                    {
                        StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal };
                        styleRow.Children.Add(new TextBlock { Text = style.Name + ":", Width = 120, Foreground = System.Windows.Media.Brushes.White });
                        styleRow.Children.Add(new TextBlock { Text = style.Value.GetString(), Foreground = System.Windows.Media.Brushes.LightGray });
                        stylesContainer.Children.Add(styleRow);
                    }
                }
                AppliedRulesPanel.Children.Add(stylesContainer);
            }
        }

        private string CleanCssKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return string.Empty;

            // Удаляем управляющие символы, неразрывные пробелы и обрезаем двоеточие.
            string cleaned = new string(key.ToCharArray()
                .Where(c => !char.IsControl(c))
                .ToArray())
                .Replace('\u00A0', ' ')
                .Trim()
                .TrimEnd(':')
                .Trim();

            return cleaned;
        }

        /// <summary>
        /// Обработчик нажатия на кнопку "Открыть файл" для CSS-правила.
        /// </summary>
        private void OpenCssFile_Click(object sender, RoutedEventArgs e)
        {
            Button button = sender as Button;
            if (button == null) return;

            string filePath = button.Tag as string;
            if (string.IsNullOrEmpty(filePath) || filePath.Equals("Internal/Inline Style", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("Это внутренний или инлайн-стиль, файл для редактирования не найден.");
                return;
            }

            // ПРЕДПОЛАГАЕТСЯ СОПОСТАВЛЕНИЕ URL (http://localhost:8000/css/main.css) с локальным путем
            string projectUrlPrefix = AddressBar.Text.Substring(0, AddressBar.Text.LastIndexOf('/') + 1);

            if (filePath.StartsWith(projectUrlPrefix) && !string.IsNullOrEmpty(currentProjectPath))
            {
                // Получаем относительный путь (например, 'css/main.css')
                string relativePath = filePath.Substring(projectUrlPrefix.Length);

                // Получаем полный локальный путь
                string localPath = System.IO.Path.Combine(currentProjectPath, relativePath);

                if (File.Exists(localPath))
                {
                    // Здесь вызывается ваш метод открытия файла в редакторе
                    // OpenFileInEditor(localPath); 
                    MessageBox.Show($"Открытие файла для редактирования: {localPath}");
                }
                else
                {
                    MessageBox.Show($"Файл CSS не найден по локальному пути: {localPath}");
                }
            }
            else
            {
                MessageBox.Show("Файл CSS находится вне текущего проекта и не может быть отредактирован.");
            }
        }

        private void DisplayElementProperties(JsonElement propertiesElement)
        {
            // Очистка предыдущих значений
            ElementTag.Text = "";
            ElementId.Text = "";
            ElementClass.Text = "";

            if (propertiesElement.ValueKind == JsonValueKind.Object)
            {
                // Tag (только для чтения)
                if (propertiesElement.TryGetProperty("tag", out var tagProp))
                {
                    ElementTag.Text = tagProp.GetString()?.ToUpperInvariant() ?? "";
                }

                // ID (для редактирования)
                if (propertiesElement.TryGetProperty("id", out var idProp))
                {
                    ElementId.Text = idProp.GetString() ?? "";
                }

                // Class (для редактирования)
                if (propertiesElement.TryGetProperty("class", out var classProp))
                {
                    // JS иногда передает classNames в виде "c1 c2 c3", просто отображаем
                    ElementClass.Text = classProp.GetString() ?? "";
                }
            }
        }
        private List<CssRule> FindMatchingCssRules(string tag, string id, string classes, List<CssRule> allRules)
        {
            if (string.IsNullOrEmpty(tag) || allRules == null) return new List<CssRule>();

            tag = tag.ToLowerInvariant();
            id = id.Trim().ToLowerInvariant();
            var classList = classes.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                                   .Select(c => c.Trim().ToLowerInvariant())
                                   .Where(c => !string.IsNullOrEmpty(c))
                                   .ToHashSet();

            var matchingRules = new List<CssRule>();
            bool hasIdOrClasses = !string.IsNullOrEmpty(id) || classList.Any();

            foreach (var rule in allRules)
            {
                string normalizedSelector = rule.Selector.ToLowerInvariant();
                bool ruleMatches = false;

                // Разделяем составной селектор по запятой (h1, .class)
                var parts = normalizedSelector.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);

                foreach (var part in parts)
                {
                    string cleanPart = part.Trim();
                    if (string.IsNullOrEmpty(cleanPart)) continue;

                    bool partMatches = false;

                    // --- 1. ПРИОРИТЕТ ID (#myid) ---
                    if (!string.IsNullOrEmpty(id) && cleanPart.Contains($"#{id}"))
                    {
                        partMatches = true;
                    }

                    // --- 2. ПРИОРИТЕТ КЛАССОВ (.myclass) ---
                    if (!partMatches)
                    {
                        foreach (var cls in classList)
                        {
                            // Ищем .class, .class:hover, .parent .class и т.п.
                            if (cleanPart.Contains($".{cls}"))
                            {
                                partMatches = true;
                                break;
                            }
                        }
                    }

                    // --- 3. СОПОСТАВЛЕНИЕ ПО ТЕГУ И УНИВЕРСАЛЬНЫЙ СЕЛЕКТОР (body, div, *) ---
                    if (!partMatches)
                    {
                        // Исключаем простые селекторы по тегу, если есть классы/ID
                        if (cleanPart == "*" || cleanPart == tag)
                        {
                            // Если у элемента есть ID или Класс, мы игнорируем простые селекторы тега, 
                            // чтобы избежать вывода базовых стилей
                            if (hasIdOrClasses)
                            {
                                // Однако, если это селектор 'body' или 'html', он должен пройти, так как они всегда применяются
                                if (tag == "body" || tag == "html")
                                {
                                    partMatches = true;
                                }
                                else
                                {
                                    // Игнорируем простые div, h1 и т.п.
                                    partMatches = false;
                                }
                            }
                            else
                            {
                                // Если классов/ID нет, то простой тег или * совпадают
                                partMatches = true;
                            }
                        }
                        // Селекторы, начинающиеся с тега, но имеющие модификаторы (div.my-class, div#my-id)
                        else if (cleanPart.StartsWith(tag) && (cleanPart.Contains('.') || cleanPart.Contains('#')))
                        {
                            partMatches = true;
                        }
                    }

                    if (partMatches)
                    {
                        ruleMatches = true;
                        break;
                    }
                }

                if (ruleMatches)
                {
                    matchingRules.Add(rule);
                }
            }

            return matchingRules.Distinct().ToList();
        }

        /// <summary>
        /// Динамически отображает редактируемые инлайн-стили.
        /// </summary>
        private void DisplayElementStyles(JsonElement stylesElement)
        {
            DynamicInlineStylesPanel.Children.Clear();

            if (stylesElement.ValueKind != JsonValueKind.Object || stylesElement.EnumerateObject().Count() == 0)
            {
                DynamicInlineStylesPanel.Children.Add(new TextBlock { Text = "Нет инлайн стилей." });
                return;
            }

            foreach (var property in stylesElement.EnumerateObject())
            {
                StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };

                TextBox propName = new TextBox
                {
                    Text = property.Name,
                    Width = 120,
                    IsReadOnly = true,
                    Background = System.Windows.Media.Brushes.Transparent
                };

                TextBox propValue = new TextBox
                {
                    Text = property.Value.GetString(),
                    Width = 150,
                    Margin = new Thickness(5, 0, 0, 0)
                };

                propValue.LostFocus += InlineStyleValue_LostFocus;

                styleRow.Children.Add(propName);
                styleRow.Children.Add(propValue);
                DynamicInlineStylesPanel.Children.Add(styleRow);
            }
        }

        /// <summary>
        /// Отображает вычисляемые стили (только для чтения), примененные через классы.
        /// </summary>
        private void DisplayComputedStyles(JsonElement stylesElement)
        {
            ComputedStylesPanel.Children.Clear();

            if (stylesElement.ValueKind != JsonValueKind.Object || stylesElement.EnumerateObject().Count() == 0)
            {
                ComputedStylesPanel.Children.Add(new TextBlock { Text = "Нет примененных стилей по классу." });
                return;
            }

            foreach (var property in stylesElement.EnumerateObject())
            {
                StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };

                styleRow.Children.Add(new TextBlock
                {
                    Text = property.Name + ":",
                    Width = 120,
                    Foreground = System.Windows.Media.Brushes.Gray
                });

                styleRow.Children.Add(new TextBlock
                {
                    Text = property.Value.GetString(),
                    Width = 150,
                    Margin = new Thickness(5, 0, 0, 0)
                });

                ComputedStylesPanel.Children.Add(styleRow);
            }
        }

        private async void InlineStyleValue_LostFocus(object sender, RoutedEventArgs e)
        {
            if (currentTargetLine <= 0) return;

            TextBox valueBox = sender as TextBox;
            if (valueBox == null) return;

            // Получаем имя свойства из TextBox (родительский элемент)
            StackPanel parentRow = valueBox.Parent as StackPanel;
            TextBox nameBox = parentRow.Children.OfType<TextBox>().FirstOrDefault(tb => tb.IsReadOnly);

            if (nameBox == null) return;

            string cssProperty = nameBox.Text;
            string cssValue = valueBox.Text;

            // 1. Модифицируем код в редакторе (аналогично ID/Class, но сложнее, т.к. стили инлайн)
            // *** Этот шаг лучше пока пропустить или упростить, фокусируясь на Live-редактировании ***
            // codeEditor.Text = ModifyCodeForInlineStyle(codeEditor.Text, currentTargetLine, cssProperty, cssValue);

            // 2. LIVE-редактирование в WebView
            // Отправляем команду в JS, чтобы найти элемент и изменить его инлайн-стиль
            string script = $@"
        (function() {{
            const elements = document.querySelectorAll('[data-line=""{currentTargetLine}""]');
            if(elements.length > 0) {{
                elements[0].style['{cssProperty}'] = '{cssValue}';
            }}
        }})();
    ";
            await webView.CoreWebView2.ExecuteScriptAsync(script);

            // 3. Сохраняем файл, чтобы изменения попали в исходник
            // (Пока не реализовано надежное редактирование в коде, этот шаг может быть отключен)
            // SaveCurrentFile();
        }





        // Вспомогательный метод для поиска ProjectItem и раскрытия папок
        private ProjectItem FindProjectItem(ProjectItem root, string targetPath)
        {
            if (root.Path.Equals(targetPath, StringComparison.OrdinalIgnoreCase))
            {
                // Если нашли, убеждаемся, что все родители раскрыты
                ProjectItem current = root.Parent;
                while (current != null)
                {
                    current.IsExpanded = true;
                    current = current.Parent;
                }
                return root;
            }

            foreach (var child in root.Children)
            {
                var found = FindProjectItem(child, targetPath);
                if (found != null)
                {
                    root.IsExpanded = true; // Раскрываем родителя при восхождении
                    return found;
                }
            }
            return null;
        }

        private void ApplyInspectorMarkers(string filePath)
        {
            // Разметка применяется только к HTML и PHP файлам
            if (Path.GetExtension(filePath).ToLower() != ".php" && Path.GetExtension(filePath).ToLower() != ".html")
            {
                return;
            }

            try
            {
                // 1. Читаем текущий контент
                string fileContent = System.IO.File.ReadAllText(filePath);

                // Переменные для инъекции (рабочий шаблон)
                string filePlaceholder = "<?php echo __FILE__; ?>";
                string linePlaceholder = "<?php echo __LINE__; ?>";
                string phpInjectionTemplate = $" data-file=\"{filePlaceholder}\" data-line=\"{linePlaceholder}\"";

                // Маркер для проверки (используется для пропуска уже корректных строк)
                string inspectionMarker = $"data-file=\"{filePlaceholder}\" data-line";

                // 2. Определение регулярных выражений для ЦЕЛЕВОЙ ОЧИСТКИ

                // Шаблон 1: Удаляет PHP-инъекции (например, <?php echo ' data-file="..." ...' ?>)
                // Сделан агрессивным, чтобы удалить весь блок PHP.
                string cleanupPhpPattern = @"\s*<\?php\s*echo.*?data-file.*?data-line.*?\?>\s*";

                // Шаблон 2: Удаляет статический вывод data-атрибутов с PHP-переменными
                // Убрали ">" в конце, чтобы ловить незакрытые теги.
                string cleanupStaticPattern = @"\s*data-file=[""']?<\?php.*?[""']?\s*data-line=[""']?<\?php.*?[""']?";

                // Шаблон 3: Аварийная очистка остатков (echo, __LINE__, __FILE__ и т.д.)
                // Ловит остатки поврежденного кода внутри тега.
                string cleanupDamagedCode = @"\s*(echo|__LINE__|__FILE__|data-file|data-line)[^= ]*\s*";


                // 3. Разбиваем на строки для построчной обработки
                string[] lines = fileContent.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
                List<string> newLines = new List<string>();

                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];

                    // Если строка содержит открывающий HTML-тег, но не внутри чистого PHP-блока
                    if (System.Text.RegularExpressions.Regex.IsMatch(line, @"<\w+[^>]*>")
                        && !line.Contains("<?php") && !line.Contains("?>"))
                    {
                        // Проверяем, содержит ли строка уже наш целевой маркер.
                        if (line.Contains(inspectionMarker))
                        {
                            newLines.Add(line);
                            continue; // Пропускаем, если разметка уже корректна.
                        }

                        // --- ПОСТРОЧНАЯ ОЧИСТКА И ИНЪЕКЦИЯ ВНУТРИ ТЕГА ---

                        // Шаг 1: Находим первый HTML-тег в строке
                        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(line, @"(<\w+[^>]*>)");

                        if (match.Success)
                        {
                            string fullTag = match.Groups[1].Value;
                            string tagStart = fullTag.Substring(0, fullTag.Length - 1); // Содержимое тега без ">"

                            // Применяем все три шаблона очистки к содержимому тега (tagStart)

                            // 1. Очистка PHP-инъекции (Шаблон 1)
                            string cleanedTagStart = System.Text.RegularExpressions.Regex.Replace(
                                tagStart, cleanupPhpPattern, " ",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                            ).Trim();

                            // 2. Очистка статической разметки (Шаблон 2)
                            cleanedTagStart = System.Text.RegularExpressions.Regex.Replace(
                                cleanedTagStart, cleanupStaticPattern, " ",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                            ).Trim();

                            // 3. Аварийная очистка остатков (Шаблон 3)
                            cleanedTagStart = System.Text.RegularExpressions.Regex.Replace(
                                cleanedTagStart, cleanupDamagedCode, " ",
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                            ).Trim();

                            // 4. Вставляем новый, стандартизированный маркер
                            string newTagContent = $"{cleanedTagStart}{phpInjectionTemplate}>";

                            // Заменяем старый тег в строке на новый, размеченный тег.
                            line = line.Replace(match.Groups[1].Value, newTagContent);
                        }

                        newLines.Add(line);
                    }
                    else
                    {
                        // --- Аварийная очистка для строк, содержащих чистый PHP, но имеющих старую инъекцию ---

                        // Если строка — чистый PHP-код, но содержит старую инъекцию, удаляем инъекцию, оставляем остальное.
                        if (System.Text.RegularExpressions.Regex.IsMatch(line, cleanupPhpPattern, System.Text.RegularExpressions.RegexOptions.Singleline))
                        {
                            line = System.Text.RegularExpressions.Regex.Replace(
                                line,
                                cleanupPhpPattern,
                                "", // Удаляем инъекцию, заменяя на пустую строку
                                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline
                            ).Trim();
                        }

                        // Если строка после очистки становится пустой, мы ее не добавляем, 
                        // иначе добавляем (включая чистый <?php include '...' ?>)
                        if (!string.IsNullOrWhiteSpace(line))
                        {
                            newLines.Add(line);
                        }
                    }
                }

                // 4. Перезаписываем файл
                System.IO.File.WriteAllLines(filePath, newLines);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Ошибка разметки инспектора: {ex.Message}");
            }
        }

        private void ProcessAllProjectFiles(string directoryPath)
        {
            if (!System.IO.Directory.Exists(directoryPath))
            {
                return;
            }

            // 1. Обработка файлов в текущей директории
            try
            {
                string[] files = System.IO.Directory.GetFiles(directoryPath);
                foreach (string filePath in files)
                {
                    // Вызываем нашу рабочую функцию для каждого файла
                    ApplyInspectorMarkers(filePath);
                }
            }
            catch (System.Exception ex)
            {
                // Можно логировать, если есть ошибка доступа к файлу
                // Console.WriteLine($"Ошибка при обработке файлов в {directoryPath}: {ex.Message}");
            }

            // 2. Рекурсивный вызов для поддиректорий
            try
            {
                string[] directories = System.IO.Directory.GetDirectories(directoryPath);
                foreach (string subDirectoryPath in directories)
                {
                    // Игнорируем стандартные системные/проектные папки
                    if (System.IO.Path.GetFileName(subDirectoryPath).Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                        System.IO.Path.GetFileName(subDirectoryPath).Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                        System.IO.Path.GetFileName(subDirectoryPath).Equals("obj", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    ProcessAllProjectFiles(subDirectoryPath);
                }
            }
            catch (System.Exception ex)
            {
                // Можно логировать, если есть ошибка доступа к директории
                // Console.WriteLine($"Ошибка при обработке директории {directoryPath}: {ex.Message}");
            }
        }

        private bool SelectAndFocusItem(ProjectItem item)
        {
            if (item == null) return false;

            // Находим TreeViewItem, который отображает нашу модель ProjectItem.
            // Начинаем с верхнего уровня, если item является корневым элементом.
            DependencyObject container = projectTree.ItemContainerGenerator.ContainerFromItem(item);

            // Если элемент не корневой, ищем его внутри TreeView
            if (container == null)
            {
                // Ищем рекурсивно внутри раскрытых родителей
                var parentItem = item.Parent;
                while (parentItem != null)
                {
                    // Получаем визуальный контейнер родителя
                    TreeViewItem parentContainer = (TreeViewItem)projectTree.ItemContainerGenerator.ContainerFromItem(parentItem);
                    if (parentContainer != null)
                    {
                        // Пытаемся получить контейнер из генератора дочерних элементов
                        container = parentContainer.ItemContainerGenerator.ContainerFromItem(item);
                        if (container != null) break;
                    }
                    parentItem = parentItem.Parent;
                }
            }

            if (container is TreeViewItem tvi)
            {
                // Устанавливаем IsSelected и фокусируемся
                tvi.IsSelected = true;
                tvi.Focus();
                return true;
            }

            return false;
        }

        private void AddInlineStyle_Click(object sender, RoutedEventArgs e)
        {
            StackPanel styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };

            TextBox propName = new TextBox
            {
                Text = "новое-свойство",
                Width = 120,
                Focusable = true,
                // Подсвечиваем, что это поле требует ввода
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(50, 50, 50))
            };
            propName.LostFocus += InlineStyleName_LostFocus;

            TextBox propValue = new TextBox
            {
                Text = "",
                Width = 150,
                Margin = new Thickness(5, 0, 0, 0)
            };
            propValue.LostFocus += InlineStyleValue_LostFocus;

            styleRow.Children.Add(propName);
            styleRow.Children.Add(propValue);

            // Добавляем в динамический контейнер
            DynamicInlineStylesPanel.Children.Add(styleRow);

            propName.Focus();
        }

        // Вспомогательный метод для установки подсветки синтаксиса
        private void SetSyntaxHighlighting(string path)
        {
            switch (System.IO.Path.GetExtension(path).ToLower())
            {
                case ".html":
                case ".php":
                    codeEditor.SyntaxHighlighting = ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("HTML");
                    break;
                case ".css":
                    codeEditor.SyntaxHighlighting = ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("CSS");
                    break;
                case ".js":
                    codeEditor.SyntaxHighlighting = ICSharpCode.AvalonEdit.Highlighting.HighlightingManager.Instance.GetDefinition("JavaScript");
                    break;
                default:
                    codeEditor.SyntaxHighlighting = null;
                    break;
            }
        }

        private async void InlineStyleName_LostFocus(object sender, RoutedEventArgs e)
        {
            TextBox nameBox = sender as TextBox;
            if (nameBox == null) return;

            string newPropertyName = nameBox.Text.Trim();

            // Если имя не введено, удаляем созданную строку.
            if (string.IsNullOrWhiteSpace(newPropertyName) || newPropertyName.Equals("новое-свойство", StringComparison.OrdinalIgnoreCase))
            {
                StackPanel parentRow = nameBox.Parent as StackPanel;
                if (parentRow != null)
                {
                    DynamicInlineStylesPanel.Children.Remove(parentRow);
                }
                return;
            }

            // Если имя введено, делаем поле имени недоступным для редактирования
            nameBox.IsReadOnly = true;
            nameBox.Background = System.Windows.Media.Brushes.Transparent;

            // Перемещаем фокус на поле значения
            StackPanel row = nameBox.Parent as StackPanel;
            if (row != null && row.Children.Count > 1 && row.Children[1] is TextBox valueBox)
            {
                valueBox.Focus();
            }
        }

        // Запасной метод поиска, если нет data-атрибутов
        private (string filePath, int lineNumber)? FindHtmlInProject(string htmlSnippet, string folderPath)
        {
            // ФИКС 1: Проверка на null или пустую строку
            if (string.IsNullOrWhiteSpace(htmlSnippet) || string.IsNullOrWhiteSpace(folderPath))
                return null;

            // Проверяем существование директории, чтобы не упасть на Directory.GetFiles
            if (!Directory.Exists(folderPath))
                return null;

            foreach (var file in Directory.GetFiles(folderPath, "*.*", SearchOption.AllDirectories))
            {
                string extension = System.IO.Path.GetExtension(file).ToLower();
                if (extension != ".php" && extension != ".html") continue;

                try
                {
                    // ФИКС 2: Выносим Trim за пределы цикла чтения строк для производительности
                    string trimmedSnippet = htmlSnippet.Trim();
                    if (string.IsNullOrEmpty(trimmedSnippet)) continue;

                    string[] lines = File.ReadAllLines(file);

                    for (int i = 0; i < lines.Length; i++)
                    {
                        // Используем StringComparison для более надежного поиска
                        if (lines[i].Contains(trimmedSnippet, StringComparison.OrdinalIgnoreCase))
                        {
                            return (file, i + 1);
                        }
                    }
                }
                catch (Exception)
                {
                    // Игнорируем ошибки доступа к файлам
                    continue;
                }
            }
            return null;
        }


        private void WebView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Активируем инспектор при нажатии Ctrl
            if (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl)
            {
                webView.CoreWebView2.ExecuteScriptAsync("enableHoverInspector();");
                e.Handled = true;
            }
        }

        private void WebView_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            // Деактивируем инспектор при отпускании Ctrl
            if (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl)
            {
                webView.CoreWebView2.ExecuteScriptAsync("disableHoverInspector();");
                e.Handled = true;
            }
        }

        private void EnableInspectorMode()
        {
            overlay.Visibility = Visibility.Visible;
            inspectorEnabled = true;
            webView.CoreWebView2.ExecuteScriptAsync("enableHoverInspector();");
        }

        private void DisableInspectorMode()
        {
            overlay.Visibility = Visibility.Collapsed;
            inspectorEnabled = false;
            webView.CoreWebView2.ExecuteScriptAsync("disableHoverInspector();");
        }



        private void CoreWebView2_AcceleratorKeyPressed(object? sender, CoreWebView2AcceleratorKeyPressedEventArgs e)
        {
            // Этот метод можно оставить пустым или удалить, так как мы используем PreviewKeyDown на самом WebView
            // для лучшей совместимости с WPF и горячими клавишами.
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (e.Key == Key.Z) // CTRL+Z (Undo)
                {
                    if (undoStack.Count > 0)
                    {
                        var action = undoStack.Pop();
                        action.Invoke();
                        redoStack.Push(action);
                    }
                    e.Handled = true;
                }
                else if (e.Key == Key.Y) // CTRL+Y (Redo)
                {
                    if (redoStack.Count > 0)
                    {
                        var action = redoStack.Pop();
                        action.Invoke();
                        undoStack.Push(action);
                    }
                    e.Handled = true;
                }
            }
        }


        private async void CreateProject_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string projectName = "NewWebsite";

                _projectManager.CreateNewProject(desktop, projectName);

                currentProjectPath = _projectManager.CurrentProjectPath; // Обновляем

                await Task.Delay(500);

                // Запускаем сервер PHP
                _phpServer.StartServer(_phpPath, currentProjectPath);

                // Запускаем MySQL
                StartMySqlServer();

                await Task.Delay(500);

                // Подключаем WebView к серверу
                await webView.EnsureCoreWebView2Async();
                webView.Source = new Uri($"http://localhost:{_phpServer.Port}/index.php");

                // Загружаем дерево проекта
                LoadProjectTree(currentProjectPath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Ошибка создания проекта: {ex.Message}");
            }
        }

        private void OpenProject_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog();
            if (dialog.ShowDialog() == true)
            {

                _projectManager.OpenProject(dialog.FolderName);
                currentProjectPath = _projectManager.CurrentProjectPath;
                LoadProjectTree(currentProjectPath);
                ProcessAllProjectFiles(currentProjectPath);
                _phpServer.StartServer(_phpPath, currentProjectPath);

                // Запускаем MySQL
                StartMySqlServer();

                webView.Source = new Uri($"http://localhost:{_phpServer.Port}/index.php");
            }
        }

        private void OpenProjectView_Click(object sender, RoutedEventArgs e)
        {
            webView.Visibility = Visibility.Visible;
            webViewDatabase.Visibility = Visibility.Collapsed;
            AddressBar.Text = webView.Source?.ToString() ?? "http://localhost:8000/index.php";

            // Визуальное выделение активной кнопки
            ProjectButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6FFE6"));
            DatabaseButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E6F2FF"));
        }

        private void OpenDatabase_Click(object sender, RoutedEventArgs e)
        {
            if (webViewDatabase.CoreWebView2 == null) return;

            // Переключаем видимость
            webView.Visibility = Visibility.Collapsed;
            webViewDatabase.Visibility = Visibility.Visible;

            // Визуальное выделение активной кнопки
            ProjectButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F0F0F0"));
            DatabaseButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#CCE8FF"));

            string toolsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
            string sourceAdminer = Path.Combine(toolsPath, "adminer.php");
            string autoLoginAdminer = Path.Combine(toolsPath, "adminer-auto-login.php");

            if (!File.Exists(sourceAdminer))
            {
                MessageBox.Show("Файл adminer.php не найден. Пожалуйста, скачайте его и положите в папку Tools программы.", "Adminer не найден", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // Создаем или обновляем файл автологина динамически
            string autoLoginContent = @"<?php
function adminer_object() {
    $baseClass = null;
    foreach (get_declared_classes() as $c) {
        if (method_exists($c, 'login') && method_exists($c, 'credentials') && method_exists($c, 'bruteForceKey')) {
            if ($c !== 'AdminerSoftwareAutoLogin' && $c !== 'BaseAdminerClass') {
                $baseClass = $c;
                // Отдаем приоритет классу, в названии которого есть Adminer
                if (stripos($c, 'Adminer') !== false) {
                    break;
                }
            }
        }
    }
    
    if ($baseClass) {
        if (!class_exists('BaseAdminerClass', false)) {
            class_alias($baseClass, 'BaseAdminerClass');
        }
        if (!class_exists('AdminerSoftwareAutoLogin', false)) {
            class AdminerSoftwareAutoLogin extends BaseAdminerClass {
                function credentials() { return array('127.0.0.1', 'root', ''); }
                function login($login, $password) { return true; }
            }
        }
        return new AdminerSoftwareAutoLogin();
    }
    
    return null;
}
include './adminer.php';
?>";
            File.WriteAllText(autoLoginAdminer, autoLoginContent);

            // Запускаем базу данных, если она еще не запущена
            StartMySqlServer();

            _adminerServer.StartServer(_phpPath, toolsPath);
            // Запускаем отдельный сервер для Adminer, если он еще не запущен
            if (_adminerServer.Port == 8080) // 8080 - порт по умолчанию, значит не запущен
            {
                try
                {
                    _adminerServer.StartServer(_phpPath, toolsPath);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка запуска сервера для Adminer: {ex.Message}");
                    return;
                }
            }

            // Загружаем Adminer только если он еще не загружен или если мы хотим обновить его
            if (webViewDatabase.Source == null || webViewDatabase.Source.ToString() == "about:blank")
            {
                webViewDatabase.Source = new Uri($"http://localhost:{_adminerServer.Port}/adminer-auto-login.php?server=127.0.0.1&username=root");
            }

            AddressBar.Text = webViewDatabase.Source.ToString();
        }

        private void LoadProjectTree(string folderPath)
        {
            var rootItem = LoadProjectItems(folderPath); // Использует обновленный LoadProjectItems
            projectTree.Items.Clear();
            rootItem.IsExpanded = true;
            projectTree.Items.Add(rootItem);
        }

        private void TreeViewItem_Expanded(object sender, RoutedEventArgs e)
        {
            if (e.Source is TreeViewItem tvi && tvi.DataContext is ProjectItem item)
            {
                item.IsExpanded = true;
            }
        }

        private void TreeViewItem_Collapsed(object sender, RoutedEventArgs e)
        {
            if (e.Source is TreeViewItem tvi && tvi.DataContext is ProjectItem item)
            {
                item.IsExpanded = false;
            }
        }

        // Этот метод больше не нужен, так как мы используем ProjectItem с привязкой данных
        /*
        private void AddDirectoryNodes(TreeViewItem parentItem, string folderPath)
        {
            // ...
        }
        */

        // Обработчик выделения элемента в дереве (нужен для загрузки кода в редактор)
        private void ProjectTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is ProjectItem item && !item.IsFolder)
            {
                OpenEditorFile(item.Path);
            }
        }

        // Создать файл
        private void CreateFile_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem parent)
            {
                string parentPath = parent.IsFolder ? parent.Path : System.IO.Path.GetDirectoryName(parent.Path); // Убедимся, что это папка
                if (Directory.Exists(parentPath))
                {
                    string newFileName = "NewFile.txt";
                    string newFilePath = System.IO.Path.Combine(parentPath, newFileName);

                    // Генерируем уникальное имя
                    int count = 1;
                    while (File.Exists(newFilePath))
                    {
                        newFileName = $"NewFile{count}.txt";
                        newFilePath = System.IO.Path.Combine(parentPath, newFileName);
                        count++;
                    }

                    File.Create(newFilePath).Dispose();

                    // Добавляем новый элемент в коллекцию
                    var newFileItem = new ProjectItem
                    {
                        Name = System.IO.Path.GetFileName(newFilePath),
                        Path = newFilePath,
                        IsFolder = false,
                        Parent = parent.IsFolder ? parent : parent.Parent // Родитель - папка
                    };
                    (parent.IsFolder ? parent.Children : parent.Parent.Children).Add(newFileItem);

                    // Перезагружаем дерево с сохранением состояния
                    LoadProjectTreePreserveState(currentProjectPath);

                    // Добавляем действие в undo стек
                    undoStack.Push(() =>
                    {
                        if (File.Exists(newFilePath)) File.Delete(newFilePath);
                        LoadProjectTreePreserveState(currentProjectPath);
                    });

                    redoStack.Clear();
                }
            }
        }


        // Создать папку
        private void CreateFolder_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem parent)
            {
                string parentPath = parent.IsFolder ? parent.Path : System.IO.Path.GetDirectoryName(parent.Path);
                if (Directory.Exists(parentPath))
                {
                    string newFolderName = "NewFolder";
                    string newFolderPath = System.IO.Path.Combine(parentPath, newFolderName);

                    // Генерируем уникальное имя
                    int count = 1;
                    while (Directory.Exists(newFolderPath))
                    {
                        newFolderName = $"NewFolder{count}";
                        newFolderPath = System.IO.Path.Combine(parentPath, newFolderName);
                        count++;
                    }

                    Directory.CreateDirectory(newFolderPath);

                    // Создаем новый ProjectItem
                    var newFolderItem = new ProjectItem
                    {
                        Name = System.IO.Path.GetFileName(newFolderPath),
                        Path = newFolderPath,
                        IsFolder = true,
                        Parent = parent.IsFolder ? parent : parent.Parent
                    };

                    // Добавляем в коллекцию детей родителя
                    (parent.IsFolder ? parent.Children : parent.Parent.Children).Add(newFolderItem);

                    LoadProjectTreePreserveState(currentProjectPath); // Обновляем

                    // Добавляем в undo стек
                    undoStack.Push(() =>
                    {
                        if (Directory.Exists(newFolderPath)) IOUtils.DeleteDirectoryRobust(newFolderPath);
                        LoadProjectTreePreserveState(currentProjectPath);
                    });

                    redoStack.Clear();
                }
            }
        }


        // Вырезать
        private void Cut_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem item)
            {
                clipboardPath = item.Path;
                isCutOperation = true;
            }
        }

        // Копировать
        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem item)
            {
                clipboardPath = item.Path;
                isCutOperation = false;
            }
        }

        // Получаем раскрытые пути
        private HashSet<string> GetExpandedPaths(ProjectItem item)
        {
            var expanded = new HashSet<string>();
            if (item.IsExpanded)
                expanded.Add(item.Path);

            foreach (var child in item.Children)
                expanded.UnionWith(GetExpandedPaths(child));

            return expanded;
        }

        // Восстанавливаем состояние раскрытия
        private void RestoreExpandedState(ProjectItem item, HashSet<string> expandedPaths)
        {
            if (expandedPaths.Contains(item.Path))
            {
                item.IsExpanded = true;
            }

            foreach (var child in item.Children)
                RestoreExpandedState(child, expandedPaths);
        }

        // Использование при перезагрузке дерева
        private void LoadProjectTreePreserveState(string folderPath)
        {
            if (projectTree.Items.Count == 0) return;

            // 1. Сохраняем раскрытые узлы
            var expandedPaths = GetExpandedPaths((ProjectItem)projectTree.Items[0]);

            // 2. Загружаем дерево заново
            var rootItem = LoadProjectItems(folderPath);
            projectTree.Items.Clear();
            rootItem.IsExpanded = true;
            projectTree.Items.Add(rootItem);

            // 3. Восстанавливаем раскрытые узлы
            RestoreExpandedState(rootItem, expandedPaths);
        }

        // Вставить
        private void Paste_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem parent && !string.IsNullOrEmpty(clipboardPath))
            {
                string parentPath = parent.IsFolder ? parent.Path : System.IO.Path.GetDirectoryName(parent.Path);
                string originalName = System.IO.Path.GetFileName(clipboardPath);
                string destPath = System.IO.Path.Combine(parentPath, originalName); // Исправлено: объединяем с именем файла/папки

                // Генерируем уникальное имя, если файл/папка уже существует
                int copyIndex = 1;
                string nameWithoutExt = System.IO.Path.GetFileNameWithoutExtension(originalName);
                string ext = System.IO.Path.GetExtension(originalName);

                // Если destPath уже существует, ищем новое имя
                while (File.Exists(destPath) || Directory.Exists(destPath))
                {
                    string newName = $"{nameWithoutExt}_copy{copyIndex}{ext}";
                    destPath = System.IO.Path.Combine(parentPath, newName);
                    copyIndex++;
                }

                try
                {
                    bool isDir = Directory.Exists(clipboardPath);
                    string originalPath = clipboardPath;

                    if (isDir)
                    {
                        CopyDirectory(originalPath, destPath);
                    }
                    else if (File.Exists(originalPath))
                    {
                        File.Copy(originalPath, destPath);
                    }

                    if (isCutOperation)
                    {
                        // В случае "Вырезать", удаляем оригинал
                        if (isDir)
                            IOUtils.DeleteDirectoryRobust(originalPath);
                        else if (File.Exists(originalPath))
                            File.Delete(originalPath);
                        isCutOperation = false;
                        clipboardPath = null; // Очищаем буфер после операции вырезания
                    }

                    // Добавляем действие в undo стек
                    undoStack.Push(() =>
                    {
                        // Undo: удаляем вставленный объект
                        if (Directory.Exists(destPath))
                            IOUtils.DeleteDirectoryRobust(destPath);
                        else if (File.Exists(destPath))
                            File.Delete(destPath);

                        // Если это была операция "Вырезать", восстанавливаем оригинал
                        if (isCutOperation)
                        {
                            if (isDir)
                                CopyDirectory(originalPath, originalPath); // Восстановление
                            else
                                File.Copy(originalPath, originalPath, true); // Восстановление
                        }
                        LoadProjectTreePreserveState(currentProjectPath);
                    });

                    redoStack.Clear();
                    LoadProjectTreePreserveState(currentProjectPath);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка вставки: {ex.Message}");
                }
            }
        }


        // Удалить
        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is ProjectItem item && !item.Path.Equals(currentProjectPath)) // Защита от удаления корня
            {
                string path = item.Path;
                bool isDir = Directory.Exists(path);

                // Создаем временную копию для восстановления (UNDO)
                string tempBackup = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString());

                try
                {
                    if (isDir) CopyDirectory(path, tempBackup);
                    else File.Copy(path, tempBackup);

                    // Удаляем
                    if (isDir) IOUtils.DeleteDirectoryRobust(path);
                    else File.Delete(path);

                    LoadProjectTreePreserveState(currentProjectPath);

                    // Добавляем действие в undo стек (восстановление из временной папки)
                    undoStack.Push(() =>
                    {
                        if (isDir) CopyDirectory(tempBackup, path);
                        else File.Copy(tempBackup, path, true);

                        // Очищаем временную папку после восстановления (необязательно, но полезно)
                        if (Directory.Exists(tempBackup)) IOUtils.DeleteDirectoryRobust(tempBackup);

                        LoadProjectTreePreserveState(currentProjectPath);
                    });

                    redoStack.Clear();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка удаления: {ex.Message}");
                    // Убеждаемся, что резервная копия удаляется, если что-то пошло не так
                    if (Directory.Exists(tempBackup)) IOUtils.DeleteDirectoryRobust(tempBackup);
                    if (File.Exists(tempBackup)) File.Delete(tempBackup);
                }
            }
        }

        // Вспомогательная функция для копирования папок
        private void CopyDirectory(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (var file in Directory.GetFiles(sourceDir))
                File.Copy(file, System.IO.Path.Combine(targetDir, System.IO.Path.GetFileName(file)), true);
            foreach (var dir in Directory.GetDirectories(sourceDir))
                CopyDirectory(dir, System.IO.Path.Combine(targetDir, System.IO.Path.GetFileName(dir)));
        }


        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);

            if (e.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                SaveCurrentFile();
                e.Handled = true;
            }
        }

        private void SaveCurrentFile()
        {
            // Вместо projectTree.SelectedItem используем нашу переменную пути
            if (!string.IsNullOrEmpty(currentTargetFile) && File.Exists(currentTargetFile))
            {
                string path = currentTargetFile;

                try
                {
                    string oldContent = File.ReadAllText(path);
                    string newContent = codeEditor.Text;

                    // Сохраняем файл по актуальному пути
                    System.IO.File.WriteAllText(path, newContent);

                    // UNDO логика
                    undoStack.Push(() =>
                    {
                        File.WriteAllText(path, oldContent);
                        if (webView.Source != null) webView.Reload();
                    });
                    redoStack.Clear();

                    // Обновляем предпросмотр
                    if (webView.Source != null)
                    {
                        webView.Reload();
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка при сохранении файла: {ex.Message}");
                }

                ApplyInspectorMarkers(path);
            }
            else
            {
                // Если вдруг currentTargetFile пустой, можно попробовать откатиться к дереву
                MessageBox.Show("Нет открытого файла для сохранения.");
            }
        }


        // ОБНОВЛЕННЫЙ КЛАСС ProjectItem - добавлен Parent
        public class ProjectItem
        {
            public string Name { get; set; }     // имя файла/папки
            public string Path { get; set; }     // полный путь
            public bool IsFolder { get; set; }   // папка или файл
            public ObservableCollection<ProjectItem> Children { get; set; } = new ObservableCollection<ProjectItem>();
            public ProjectItem Parent { get; set; } // КЛЮЧЕВОЕ: Ссылка на родителя

            public bool IsExpanded { get; set; } = false;
        }

        // ОБНОВЛЕННЫЙ МЕТОД LoadProjectItems - устанавливаем Parent
        private ProjectItem LoadProjectItems(string folderPath, ProjectItem parent = null)
        {
            var root = new ProjectItem
            {
                Name = System.IO.Path.GetFileName(folderPath),
                Path = folderPath,
                IsFolder = true,
                IsExpanded = false,
                Parent = parent
            };

            // Директории
            foreach (var dir in Directory.GetDirectories(folderPath))
            {
                // Исключаем скрытые системные папки (например, .git, .vscode и т.д.)
                if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.Hidden)) continue;
                root.Children.Add(LoadProjectItems(dir, root)); // Рекурсивный вызов с родителем
            }

            // Файлы
            foreach (var file in Directory.GetFiles(folderPath))
            {
                root.Children.Add(new ProjectItem
                {
                    Name = System.IO.Path.GetFileName(file),
                    Path = file,
                    IsFolder = false,
                    IsExpanded = false,
                    Parent = root // Устанавливаем родителя для файла
                });
            }

            return root;
        }

        private void OpenEditorFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;

            // 1. Обновляем глобальную переменную пути
            currentTargetFile = filePath;

            // 2. Загружаем текст в редактор
            codeEditor.Load(filePath);

            // 3. Устанавливаем подсветку синтаксиса
            SetSyntaxHighlighting(filePath);

            // 4. Синхронизируем дерево (выделяем файл в списке слева)
            if (projectTree.Items.Count > 0 && projectTree.Items[0] is ProjectItem rootItem)
            {
                ProjectItem targetItem = FindProjectItem(rootItem, filePath);
                if (targetItem != null)
                {
                    projectTree.SelectedItemChanged -= ProjectTree_SelectedItemChanged;
                    SelectAndFocusItem(targetItem);
                    projectTree.SelectedItemChanged += ProjectTree_SelectedItemChanged;
                }
            }
        }


        private void ExportProject_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("Функция экспорта будет добавлена позже.");
        }

        private void ReloadPreview_Click(object sender, RoutedEventArgs e)
        {
            webView.Reload();
        }

        private void StopServer_Click(object sender, RoutedEventArgs e)
        {
            _phpServer.StopServer();
        }

        private void GoButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(AddressBar.Text))
                {
                    if (webViewDatabase.Visibility == Visibility.Visible)
                        webViewDatabase.Source = new Uri(AddressBar.Text);
                    else
                        webView.Source = new Uri(AddressBar.Text);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Некорректный URL: {ex.Message}");
            }
        }



        private void CreateFolderContext_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            string parentPath = selected.IsFolder ? selected.Path : System.IO.Path.GetDirectoryName(selected.Path);

            var dialog = new InputDialog("Введите имя папки:", "Новая папка", "Новая папка");
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.InputText))
            {
                try
                {
                    string newPath = System.IO.Path.Combine(parentPath, dialog.InputText.Trim());
                    if (!Directory.Exists(newPath))
                    {
                        Directory.CreateDirectory(newPath);
                        RefreshProjectTree();
                    }
                    else MessageBox.Show("Папка уже существует.");
                }
                catch (Exception ex) { MessageBox.Show("Ошибка: " + ex.Message); }
            }
        }

        private void CreateFileContext_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            string parentPath = selected.IsFolder ? selected.Path : System.IO.Path.GetDirectoryName(selected.Path);

            var dialog = new InputDialog("Введите имя файла (с расширением):", "Новый файл", "file.php");
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.InputText))
            {
                try
                {
                    string newPath = System.IO.Path.Combine(parentPath, dialog.InputText.Trim());
                    if (!File.Exists(newPath))
                    {
                        File.WriteAllText(newPath, "");
                        RefreshProjectTree();
                        OpenEditorFile(newPath);
                    }
                    else MessageBox.Show("Файл уже существует.");
                }
                catch (Exception ex) { MessageBox.Show("Ошибка: " + ex.Message); }
            }
        }

        private void RenameItem_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            if (selected.Path == currentProjectPath) { MessageBox.Show("Нельзя переименовать корень проекта."); return; }

            var dialog = new InputDialog("Введите новое имя:", "Переименование", selected.Name);
            dialog.Owner = this;
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.InputText))
            {
                try
                {
                    string newName = dialog.InputText.Trim();
                    string parentPath = System.IO.Path.GetDirectoryName(selected.Path);
                    string newPath = System.IO.Path.Combine(parentPath, newName);

                    if (selected.IsFolder) Directory.Move(selected.Path, newPath);
                    else File.Move(selected.Path, newPath);

                    RefreshProjectTree();
                }
                catch (Exception ex) { MessageBox.Show("Ошибка: " + ex.Message); }
            }
        }

        private void DeleteItem_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            if (selected.Path == currentProjectPath) { MessageBox.Show("Нельзя удалить корень проекта."); return; }

            if (MessageBox.Show($"Вы уверены, что хотите безвозвратно удалить {(selected.IsFolder ? "папку" : "файл")} «{selected.Name}»?", "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                try
                {
                    if (selected.IsFolder) Directory.Delete(selected.Path, true);
                    else File.Delete(selected.Path);

                    RefreshProjectTree();
                }
                catch (Exception ex) { MessageBox.Show("Ошибка: " + ex.Message); }
            }
        }

        private void CopyItem_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            clipboardPath = selected.Path;
            isCutOperation = false;
        }

        private void CutItem_Click(object sender, RoutedEventArgs e)
        {
            if (projectTree.SelectedItem is not ProjectItem selected) return;
            clipboardPath = selected.Path;
            isCutOperation = true;
        }

        private void PasteItem_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(clipboardPath)) return;
            if (projectTree.SelectedItem is not ProjectItem selected) return;

            string targetDir = selected.IsFolder ? selected.Path : System.IO.Path.GetDirectoryName(selected.Path);

            try
            {
                string name = System.IO.Path.GetFileName(clipboardPath);
                string destPath = System.IO.Path.Combine(targetDir, name);

                if (isCutOperation)
                {
                    if (File.Exists(clipboardPath)) File.Move(clipboardPath, destPath);
                    else if (Directory.Exists(clipboardPath)) Directory.Move(clipboardPath, destPath);
                    clipboardPath = null; // Очищаем после перемещения
                }
                else
                {
                    if (File.Exists(clipboardPath)) File.Copy(clipboardPath, destPath, true);
                    else if (Directory.Exists(clipboardPath)) CopyDirectory(clipboardPath, destPath);
                }
                RefreshProjectTree();
            }
            catch (Exception ex) { MessageBox.Show("Ошибка: " + ex.Message); }
        }

        private void RefreshProjectTree()
        {
            LoadProjectTree(currentProjectPath);
        }

        private void ResetDatabase_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Вы уверены, что хотите ПОЛНОСТЬЮ СБРОСИТЬ базу данных? Все созданные вами таблицы и данные будут удалены безвозвратно.",
                "Предупреждение", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                try
                {
                    string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlBinPath);
                    string dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlDataPath);

                    _mySqlServer.ResetDatabase(binPath, dataPath);

                    LogAction("База данных успешно сброшена и перезапущена.", Brushes.Green);
                    MessageBox.Show("База данных успешно сброшена.");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка при сбросе базы данных: {ex.Message}");
                }
            }
        }

        private void FixDatabase_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Это действие попытается исправить ошибки InnoDB (например, 'Table doesn't exist in engine'), удалив лог-файлы и системную таблицу. Это может помочь восстановить работу, но есть риск потери данных. Продолжить?",
                "Починка БД", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlBinPath);
                    string dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, _mysqlDataPath);

                    _mySqlServer.FixDatabase(binPath, dataPath);

                    LogAction("Попытка починки базы данных завершена. Попробуйте снова.", Brushes.Blue);
                    MessageBox.Show("Попытка починки завершена. Сервер перезапущен.");
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Ошибка при починке базы данных: {ex.Message}");
                }
            }
        }

        public class ElementData
        {
            public string Tag { get; set; } = "";
            public string Text { get; set; } = "";
            public string Color { get; set; } = "";
            public string BackgroundColor { get; set; } = "";
            public string FontSize { get; set; } = "";
            public string TextAlign { get; set; } = "";
            public string FlexGrow { get; set; } = "";
            public string Display { get; set; } = "";
            public string Opacity { get; set; } = "";
            public string Visibility { get; set; } = "";
            public string BorderRadius { get; set; } = "";
            public string Width { get; set; } = "";
            public string Height { get; set; } = "";
            public string Classes { get; set; } = "";
            public string Html { get; set; } = "";
            public string Selector { get; set; } = "";
            public string Fingerprint { get; set; } = "";
            public Dictionary<string, string> Styles { get; set; } = new Dictionary<string, string>();
            public Dictionary<string, string> DefinedStyles { get; set; } = new Dictionary<string, string>();
        }

    }




}

