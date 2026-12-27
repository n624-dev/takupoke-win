using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Takupoke.Core;
using Takupoke.Infrastructure.Parsing;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Takupoke.Win;

public sealed partial class MainWindow
{
    private Window? _browserWindow;
    private WebView2? _browser;
    private ContentDialog? _pdfDialog;
    private Image? _pdfImage;
    private async Task OpenBrowser(Uri uri, string title)
    {
        if (_model.OfflineTest || _model.Locked) return;
        var epoch = _model.PrivateEpoch;
        CloseBrowser();
        var browser = new WebView2(); var window = new Window { Title = Trf($"{title} — たくポケ") };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(16, 12, 16, 12) };
        var back = IconButton(Tr("戻る"), "back", () => { if (browser.CanGoBack) browser.GoBack(); return Task.CompletedTask; });
        var forward = IconButton(Tr("進む"), "forward", () => { if (browser.CanGoForward) browser.GoForward(); return Task.CompletedTask; });
        var reload = IconButton(Tr("再読み込み"), "refresh", () => { browser.Reload(); return Task.CompletedTask; });
        var external = IconButton(Tr("既定のブラウザで開く"), "open", async () => { if (browser.Source is { } current && current.Scheme == "https") await Windows.System.Launcher.LaunchUriAsync(current); }, Tr("外部ブラウザで開く"));
        back.IsEnabled = forward.IsEnabled = reload.IsEnabled = external.IsEnabled = false;
        controls.Children.Add(back); controls.Children.Add(forward); controls.Children.Add(reload); controls.Children.Add(external);
        var root = new Grid(); root.RowDefinitions.Add(new() { Height = GridLength.Auto }); root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new ScrollViewer { Content = controls, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Grid.SetRow(browser, 1); root.Children.Add(browser);
        window.Content = root; _browserWindow = window; _browser = browser;
        var closed = false;
        window.Closed += (_, _) =>
        {
            closed = true;
            try { browser.Close(); }
            finally { if (_browser == browser) { _browser = null; _browserWindow = null; } }
        };
        bool IsCurrent() => !closed && epoch == _model.PrivateEpoch && !_model.Locked && _browser == browser;
        void CloseOwned()
        {
            if (_browser == browser) { _browser = null; _browserWindow = null; }
            if (!closed) window.Close();
        }
        window.Activate();
        try
        {
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(_model.Root, "school", "browser"), null);
            if (!IsCurrent()) { CloseOwned(); return; }
            var options = environment.CreateCoreWebView2ControllerOptions(); options.IsInPrivateModeEnabled = true;
            await browser.EnsureCoreWebView2Async(environment, options);
            if (!IsCurrent()) { CloseOwned(); return; }
            browser.CoreWebView2.Settings.IsWebMessageEnabled = false; browser.CoreWebView2.Settings.AreHostObjectsAllowed = false;
            reload.IsEnabled = external.IsEnabled = true;
            browser.CoreWebView2.HistoryChanged += (_, _) => { back.IsEnabled = browser.CanGoBack; forward.IsEnabled = browser.CanGoForward; };
            browser.CoreWebView2.DownloadStarting += (_, args) => args.Cancel = true;
            browser.CoreWebView2.NavigationStarting += (_, args) =>
            { if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var destination) || destination.Scheme != "https") args.Cancel = true; };
            browser.CoreWebView2.NewWindowRequested += (_, args) =>
            { args.Handled = true; if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var destination) && destination.Scheme == "https") browser.Source = destination; };
            browser.Source = uri;
        }
        catch
        {
            var report = IsCurrent();
            CloseOwned();
            if (report) await Message(Tr("アプリ内ブラウザを開けませんでした"), Tr("設定の「リンクの開き方」を「既定のブラウザ」に変更して、もう一度リンクを開いてください。"));
        }
    }
    private void CloseBrowser()
    {
        var browser = _browser; var window = _browserWindow; _browser = null; _browserWindow = null;
        if (window != null) window.Close(); else browser?.Close();
    }
    private async Task ShowPdf(MaterialKind kind, bool accepted)
    {
        if (_dialogOpen || _model.Locked) return;
        var owner = new object(); _dialogOwner = owner;
        Image? image = null; ContentDialog? dialog = null; var closed = false;
        try
        {
            var epoch = _model.PrivateEpoch;
            bool Current() => !closed && epoch == _model.PrivateEpoch && !_model.Locked;
            var bytes = await _model.ReadPdfAsync(kind, accepted);
            using var source = new InMemoryRandomAccessStream();
            try
            {
                using (var writer = new DataWriter(source)) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            source.Seek(0);
            var document = await PdfDocument.LoadFromStreamAsync(source);
            if (epoch != _model.PrivateEpoch || _model.Locked) return;
            if (document.PageCount is < 1 or > 12) { if (ReferenceEquals(_dialogOwner, owner)) _dialogOwner = null; await Message(Tr("PDFを表示できません"), Tr("ページ数が対応範囲外です。")); return; }
            image = new Image(); AutomationProperties.SetAutomationId(image, "pdf-page");
            _pdfImage = image;
            var label = Text(""); var pageNumber = 0u; var zoom = new Slider { Header = Tr("表示幅"), Minimum = 300, Maximum = 1600, Value = 700 };
            var rendering = false; var pending = false;
            async Task DescribePage(uint requestedPage, CancellationToken token)
            {
                string? text = null;
                try
                {
                    // Read the exact bytes being displayed, with an independent stream position.
                    using var copy = source.CloneStream();
                    copy.Seek(0);
                    text = await Task.Run(() =>
                    {
                        using var input = copy.AsStreamForRead();
                        return PdfPigLayoutReader.PageText(input, (int)requestedPage + 1, token);
                    }, token);
                }
                catch (Exception) { /* The bitmap remains usable. Never report PDF contents or parser errors. */ }
                if (Current() && !token.IsCancellationRequested && requestedPage == pageNumber)
                    AutomationProperties.SetName(image, text ?? Tr("このページから文字を読み取れませんでした。"));
            }
            async Task RenderPage()
            {
                if (!Current()) return;
                pending = true; if (rendering) return; rendering = true;
                try
                {
                    while (pending && Current())
                    {
                        pending = false; var requestedPage = pageNumber; var requestedWidth = (uint)zoom.Value;
                        using var page = document.GetPage(requestedPage); using var rendered = new InMemoryRandomAccessStream();
                        await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions { DestinationWidth = requestedWidth });
                        rendered.Seek(0); var bitmap = new BitmapImage(); await bitmap.SetSourceAsync(rendered);
                        if (!Current()) return;
                        if (requestedPage != pageNumber || requestedWidth != (uint)zoom.Value) { pending = true; continue; }
                        image.Source = bitmap;
                        label.Text = Trf($"{requestedPage + 1} / {document.PageCount}ページ");
                        if (_pdfTextRead is null)
                        {
                            _pdfTextRead = new();
                            AutomationProperties.SetName(image, Tr("このページの文字を読み取っています。"));
                            _ = DescribePage(requestedPage, _pdfTextRead.Token);
                        }
                    }
                }
                catch when (dialog is not null)
                {
                    if (Current()) { ClearPdfPage(); label.Text = Tr("PDFを表示できません"); }
                }
                finally { rendering = false; }
            }
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            controls.Children.Add(Button(Tr("前のページ"), async () => { if (Current() && pageNumber > 0) { pageNumber--; ClearPdfPage(); await RenderPage(); } })); controls.Children.Add(label);
            controls.Children.Add(Button(Tr("次のページ"), async () => { if (Current() && pageNumber + 1 < document.PageCount) { pageNumber++; ClearPdfPage(); await RenderPage(); } }));
            zoom.ValueChanged += async (_, _) => await RenderPage();
            await RenderPage();
            if (epoch != _model.PrivateEpoch || _model.Locked) return;
            dialog = new ContentDialog { XamlRoot = RootGrid.XamlRoot, Title = Tr("保存したPDF"), CloseButtonText = Tr("閉じる"),
                Content = Panel(controls, zoom, new ScrollViewer { Content = image, MaxHeight = 450, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto }) };
            _pdfDialog = dialog;
            dialog.Closing += (_, _) => { closed = true; ClearPdfPage(); };
            await dialog.ShowAsync();
        }
        finally
        {
            closed = true;
            if (ReferenceEquals(_pdfImage, image)) { ClearPdfPage(); _pdfImage = null; }
            if (ReferenceEquals(_pdfDialog, dialog)) _pdfDialog = null;
            if (ReferenceEquals(_dialogOwner, owner)) _dialogOwner = null;
            Render();
        }
    }
    private CancellationTokenSource? _pdfTextRead;
    private void ClearPdfPage()
    {
        _pdfTextRead?.Cancel(); _pdfTextRead?.Dispose(); _pdfTextRead = null;
        if (_pdfImage is not { } image) return;
        AutomationProperties.SetName(image, "");
        image.Source = null;
    }
}
