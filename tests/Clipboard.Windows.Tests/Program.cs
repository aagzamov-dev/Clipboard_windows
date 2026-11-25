using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Clipboard.Core;
using Clipboard.Windows;
using Clipboard.Windows.Native;
using Microsoft.Win32.SafeHandles;

internal static class Program
{
    private sealed class OffscreenApp : App
    {
        // WPF schedules OnStartup when the dispatcher pumps even without Application.Run.
        // Component tests must never start capture or open the real user's history.
        protected override void OnStartup(StartupEventArgs args) { }
    }
    private static int checks;
    private static string? renderDirectory;
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--isolated-clipboard"])
        {
            IsolatedClipboardChecks.Run();
            return;
        }
        if (args.Length == 2 && args[0] == "--render") { renderDirectory = Path.GetFullPath(args[1]); Directory.CreateDirectory(renderDirectory); }
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var task = Run(); var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.FromCurrentSynchronizationContext());
        Dispatcher.PushFrame(frame); task.GetAwaiter().GetResult();
        Console.WriteLine($"All {checks} Windows component checks passed (offscreen; no live window or clipboard access).");
    }

    private static async Task Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"clipboard-images-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var app = new OffscreenApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var problems = new ProblemLog(Path.Combine(directory, "problems.log"));
            typeof(App).GetProperty("Problems", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, problems);
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Clipboard;component/ModernControls.xaml", UriKind.Relative) });
            app.ApplyTheme();
            CheckShortcuts();
            CheckShortcutSettings(app, directory);
            CheckClipboardMarker();
            await CheckPasteFallback();
            using (var icon = Application.GetResourceStream(new Uri("pack://application:,,,/Clipboard;component/Assets/Clipboard.ico")).Stream)
                Check(icon.Length > 0, "Tray icon resolves from the app assembly when hosted by component tests");
            using var store = new HistoryStore(Path.Combine(directory, "history.db"));
            typeof(App).GetProperty("History", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, store);
            CheckNativeResize();
            byte[] png = CreatePng(1600, 800);
            var imageData = new DataObject();
            imageData.SetData("PNG", new MemoryStream([1, 2, 3, 4]), false);
            using (var input = new MemoryStream(png))
            {
                var source = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                imageData.SetData(DataFormats.Bitmap, source, false);
                Exception? decodeError = null;
                var recovered = ClipboardService.ReadImage(imageData, "test.exe", (context, error) => { decodeError = error; problems.Write(context, error); });
                Check(recovered is { Width: 1600, Height: 800, Kind: ItemKind.Image } && decodeError is not null, "Malformed PNG falls back to valid bitmap and records the original error");
                Check((await ImageContent.Load(recovered!, 160, default)) is { PixelWidth: 160 }, "Recovered bitmap is stored as a usable PNG");
            }
            imageData = new DataObject(); imageData.SetData("PNG", new MemoryStream([1, 2, 3, 4]), false);
            try { ClipboardService.ReadImage(imageData, "test.exe", (_, _) => { }); throw new Exception("Malformed image accepted"); }
            catch (InvalidDataException error) { Check(error.InnerException is not null, "Image failure retains decoder exception when bitmap is unavailable"); }
            imageData = new DataObject(); imageData.SetData("PNG", new MemoryStream(png), false);
            Check(ClipboardService.ReadImage(imageData, "test.exe", (_, _) => throw new Exception("Unexpected fallback")) is { Width: 1600 }, "Valid PNG still captures directly");
            Check(problems.Read().Contains("PNG decoding failed") && problems.Read().Contains("Exception"), "Persistent problem log contains context and exception details");
            File.WriteAllText(Path.Combine(directory, "problems.log"), new string('a', 2 * 1024 * 1024));
            problems.Write("rotation marker", new InvalidOperationException("diagnostic detail"));
            Check(File.Exists(Path.Combine(directory, "problems.log.previous")) && new ProblemLog(Path.Combine(directory, "problems.log")).Read().Contains("diagnostic detail"), "Problem logs rotate and remain readable after restart");
            string imagePath = Path.Combine(directory, "picture.png"); File.WriteAllBytes(imagePath, png);
            var image = new ClipboardItem { Kind = ItemKind.Image, Image = png, Width = 1600, Height = 800 };
            var file = new ClipboardItem { Kind = ItemKind.Files, Files = [imagePath] };
            var text = ClipboardItem.FromText("Selection changed to text");
            foreach (var item in new[] { image, file, text }) await store.Capture(item);
            var bitmap = await ImageContent.Load(store, image.Id, 160, default);
            Check(bitmap is { IsFrozen: true, PixelWidth: 160, PixelHeight: 80 }, "Stored image thumbnail is frozen and bounded to 160 pixels");
            bitmap = await ImageContent.Load(file, 1024, default);
            Check(bitmap is { IsFrozen: true, PixelWidth: 1024, PixelHeight: 512 }, "Explorer PNG reference decodes from a guarded local handle");
            Check((await store.Get(file.Id)).Kind == ItemKind.Files && (await store.Get(file.Id)).Files!.Single() == imagePath, "Image file preview preserves file-reference Copy/Paste semantics");
            int stride = (bitmap!.PixelWidth * bitmap.Format.BitsPerPixel + 7) / 8;
            bitmap.CopyPixels(new byte[stride * bitmap.PixelHeight], stride, 0);
            Check(true, "Decoded image remains usable after its input handle closes");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try { await ImageContent.Load(image, 160, cancellation.Token); throw new Exception("Cancellation ignored"); }
                catch (OperationCanceledException) { Check(true, "Cancelled image requests do not decode"); }
            }
            foreach (string remote in new[] { @"\\invalid.invalid\share\picture.png", "//invalid.invalid/share/picture.png", @"\\?\UNC\invalid.invalid\share\picture.png", @"\\.\C:\picture.png" })
                Check(await ImageContent.Load(file with { Files = [remote] }, 160, default) is null, "Remote/device image reference rejected before file access");
            string linked = Path.Combine(directory, "linked"); CreateJunction(linked, directory);
            Check(await ImageContent.Load(file with { Files = [Path.Combine(linked, "picture.png")] }, 160, default) is null, "Image references through linked parent directories are rejected");
            Directory.Delete(linked);
            string emptyPath = Path.Combine(directory, "empty.png"); File.WriteAllBytes(emptyPath, []);
            string largePath = Path.Combine(directory, "large.png");
            using (var large = File.Create(largePath)) large.SetLength(Limits.ImageBytes + 1L);
            foreach (string invalid in new[] { emptyPath, largePath })
            {
                try { await ImageContent.Load(file with { Files = [invalid] }, 160, default); throw new Exception("Invalid image was accepted"); }
                catch (InvalidDataException) { Check(true, "Empty/oversized local image fails without unbounded decode"); }
            }
            var emptyFile = file with { Id = Guid.NewGuid(), Files = [emptyPath] }; await store.Capture(emptyFile);
            var portrait = image with { Id = Guid.NewGuid(), Image = CreatePng(100, 300), Width = 100, Height = 300 }; await store.Capture(portrait);
            using (var source = new HwndSource(new HwndSourceParameters("Clipboard offscreen component") { WindowStyle = unchecked((int)0x80000000), Width = 200, Height = 100 }))
            {
                // A hidden composition target exercises WPF load/visibility without showing a window.
                var thumbnail = new Image(); var root = new Border { Child = thumbnail };
                var thumbnailRows = await store.Query(new());
                HistoryThumbnail.SetItem(thumbnail, thumbnailRows.Single(row => row.Id == image.Id));
                source.RootVisual = root; root.Measure(new Size(200, 100)); root.Arrange(new Rect(0, 0, 200, 100));
                await WaitFor(() => thumbnail.Source is not null);
                Check(thumbnail.Source is BitmapSource { PixelWidth: 160, PixelHeight: 80 }, "Actual thumbnail attachment loads a visible realized image");
                root.Visibility = Visibility.Collapsed; await Task.Delay(30);
                Check(thumbnail.Source is null, "Hidden history pane cancels and releases its thumbnails");
                root.Visibility = Visibility.Visible; await WaitFor(() => thumbnail.Source is not null);
                Check(thumbnail.Source is BitmapSource, "Thumbnail reloads when its pane becomes visible again");
                HistoryThumbnail.SetItem(thumbnail, thumbnailRows.Single(row => row.Id == emptyFile.Id));
                await WaitFor(() => thumbnail.ToolTip is string);
                Check(thumbnail.Source is null, "Invalid image thumbnail is contained at the async UI boundary");
                HistoryThumbnail.SetItem(thumbnail, thumbnailRows.Single(row => row.Id == image.Id));
                HistoryThumbnail.SetItem(thumbnail, thumbnailRows.Single(row => row.Id == portrait.Id));
                await WaitFor(() => thumbnail.Source is BitmapSource { PixelHeight: 160 });
                Check(thumbnail.Source is BitmapSource { PixelWidth: 53, PixelHeight: 160 }, "Recycled row cannot display the previous image's completion");
                source.RootVisual = null;
            }
            var window = new HistoryWindow();
            await CheckPinnedInvocation(window, store);
            await CheckCompactFooter(window, app, directory);
            await CheckSearchToolbar(window);
            typeof(App).GetField("popup", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, window);
            var notice = (TextBlock)window.FindName("Notice");
            window.ShowNotice(""); app.Report("Ctrl+V sent once. The destination controls whether it accepts the paste.");
            Check(notice.Text == "", "Successful automatic paste leaves no persistent message banner");
            app.ReportProblem("Copy row failed", new ClipboardWriteException("verify: marker unavailable", "Clipboard could not verify the copy. Try Copy again."));
            Check(problems.Read().Contains("Copy row failed | verify: marker unavailable") &&
                notice.Text == "Copy row failed: Clipboard could not verify the copy. Try Copy again.",
                "Copy failures keep the detailed verification reason in the log and show a plain-language notice");
            app.ReportProblem("Skipped clipboard item", new NotSupportedException("decoder unavailable"));
            Check(notice.Text.Contains("decoder unavailable"), "Capture failure shows a dismissible message");
            typeof(App).GetMethod("ClearCaptureNotice", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, null);
            Check(notice.Text == "", "Successful capture clears a previous capture warning");
            app.ReportProblem("Skipped clipboard item", new NotSupportedException("decoder unavailable"));
            window.ShowNotice("Saved to history.");
            typeof(App).GetMethod("ClearCaptureNotice", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(app, null);
            Check(notice.Text == "Saved to history.", "Capture recovery preserves newer unrelated messages");
            Invoke(window, "OnDismissNotice", window, new RoutedEventArgs());
            Check(notice.Text == "" && problems.Read().Contains("decoder unavailable"), "Dismiss button clears the message while retaining diagnostic details");
            typeof(App).GetField("popup", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, null);
            var keepOpen = (ToggleButton)window.FindName("KeepOpenButton");
            int interaction = (int)typeof(HistoryWindow).GetField("interactionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            int selection = (int)typeof(HistoryWindow).GetField("selectionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            keepOpen.IsChecked = true; keepOpen.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Invoke(window, "OnDeactivated", window, EventArgs.Empty);
            Check(window.KeepOpen && window.Topmost && (int)typeof(HistoryWindow).GetField("selectionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)! == selection, "Keep open remains above apps and bypasses deactivation dismissal");
            Check((int)typeof(HistoryWindow).GetField("interactionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)! > interaction, "Focus changes invalidate pending actions even while keep open remains enabled");
            Invoke(window, "DismissForPaste");
            Check(window.KeepOpen && (int)typeof(HistoryWindow).GetField("selectionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)! == selection, "Pasting does not dismiss a kept-open picker");
            var paste = new PasteCoordinator((_, _, _) => Task.FromResult(1u), () => 1);
            typeof(App).GetProperty("Paste", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, paste);
            paste.Remember((nint)123); Invoke(window, "RememberActivation", (nint)0);
            Check(paste.Target == 0, "Activation with no previous window clears a stale paste destination");
            using (var own = new HwndSource(new HwndSourceParameters("Clipboard activation component") { WindowStyle = unchecked((int)0x80000000), Width = 10, Height = 10 }))
            {
                paste.Remember((nint)123); Invoke(window, "RememberActivation", own.Handle);
                Check(paste.Target == 0, "Kept-open activation rejects the app's own windows as paste targets");
            }
            keepOpen.IsChecked = false; keepOpen.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Invoke(window, "OnDeactivated", window, EventArgs.Empty);
            Check(!window.KeepOpen && (int)typeof(HistoryWindow).GetField("interactionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)! > interaction, "Disabling keep open restores automatic dismissal");
            keepOpen.IsChecked = true; keepOpen.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); window.Dismiss();
            Check(!window.KeepOpen && keepOpen.IsChecked == false, "Explicit close resets keep open for the next invocation");
            var rowPin = new ToggleButton { Tag = file.Id, IsChecked = true };
            await (Task)Invoke(window, "PinRow", rowPin)!;
            Check((await store.Get(file.Id)).Pinned && (await store.Query(new(Pinned: true))).Any(row => row.Id == file.Id), "Per-row pin action persists and appears in the pinned filter");
            rowPin.IsChecked = false; await (Task)Invoke(window, "PinRow", rowPin)!;
            Check(!(await store.Get(file.Id)).Pinned && !(await store.Query(new(Pinned: true))).Any(row => row.Id == file.Id), "Per-row unpin action persists and leaves the pinned filter");
            rowPin.Tag = Guid.NewGuid(); rowPin.IsChecked = true;
            using (var failed = new HistoryStore(Path.Combine(directory, "closed.db")))
            {
                failed.Dispose(); typeof(App).GetProperty("History", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, failed);
                await (Task)Invoke(window, "PinRow", rowPin)!;
                Check(rowPin.IsChecked == false && rowPin.IsEnabled, "Failed row pin restores the previous toggle state and enables the control");
                typeof(App).GetProperty("History", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, store);
            }
            window.ShowNotice("");
            await store.Pin(image.Id, true);
            var list = (ListBox)window.FindName("HistoryList");
            var rows = await store.Query(new());
            Field(window, "ready", false); list.ItemsSource = rows; Field(window, "rows", rows); Field(window, "ready", true);
            Select(window, rows.Single(row => row.Id == file.Id));
            CheckRowPinHit(window, file.Id);
            await CheckPreviewPaneSizing(window);
            Field(window, "previewVisible", true);
            ((FrameworkElement)window.FindName("PreviewPanel")).Visibility = Visibility.Visible;
            Invoke(window, "LayoutPreview");
            Select(window, rows.Single(row => row.Id == image.Id)); await Preview(window);
            Check(((Image)window.FindName("ImagePreview")).Source is BitmapSource && ((FrameworkElement)window.FindName("ImagePreviewFrame")).Visibility == Visibility.Visible, "Stored image is shown in the actual preview controls");
            Check(((FrameworkElement)window.FindName("TextToolbar")).Visibility == Visibility.Collapsed, "Image preview leaves space by hiding text editing controls");
            Select(window, rows.Single(row => row.Id == file.Id)); await Preview(window);
            Check(((Image)window.FindName("ImagePreview")).Source is BitmapSource, "Explorer image file is shown in preview mode");
            if (renderDirectory is not null) await RenderExamples(window, image.Id);
            int previewRequests = (int)typeof(HistoryWindow).GetField("selectionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
            Invoke(window, "OnPreviewRow", new Button { Tag = text.Id }, new RoutedEventArgs(ButtonBase.ClickEvent));
            await WaitFor(() => ((TextBox)window.FindName("Editor")).Text == text.Text);
            Check((int)typeof(HistoryWindow).GetField("selectionVersion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)! == previewRequests + 1, "Switching detail rows starts one preview request instead of duplicate reads");
            Select(window, rows.Single(row => row.Id == image.Id)); var pending = Preview(window);
            Select(window, rows.Single(row => row.Id == text.Id)); var replacement = Preview(window);
            await Task.WhenAll(pending, replacement);
            Check(((Image)window.FindName("ImagePreview")).Source is null && ((TextBox)window.FindName("Editor")).Text == text.Text, "Stale image completion cannot replace a newer text selection");
            Select(window, rows.Single(row => row.Id == image.Id)); pending = Preview(window); window.Dismiss(); await pending;
            Check(((Image)window.FindName("ImagePreview")).Source is null, "Dismissed preview does not retain a late image result");
            await Preview(window);
            Check(((Image)window.FindName("ImagePreview")).Source is BitmapSource, "Image selection reloads after dismissal");
            Select(window, rows.Single(row => row.Id == file.Id)); File.Delete(imagePath); await Preview(window);
            Check(((TextBox)window.FindName("FilePreview")).Visibility == Visibility.Visible && ((TextBox)window.FindName("FilePreview")).Text == imagePath, "Moved image files retain their path preview");
            Field(window, "ready", false); list.SelectedItems.Add(rows.Single(row => row.Id == image.Id)); Field(window, "ready", true);
            await Preview(window);
            Check(!((TextBlock)window.FindName("PreviewPlaceholder")).Text.Contains("Loading"), "Unsupported image multiselection shows an explanation instead of a loading state");
            var chrome = WindowChrome.GetWindowChrome(window);
            Check(chrome.CaptionHeight == 44 && WindowChrome.GetIsHitTestVisibleInChrome((Button)window.FindName("RecordingButton")) &&
                WindowChrome.GetIsHitTestVisibleInChrome((Button)window.FindName("PreviewCloseButton")), "Native title drag region leaves both pane headers interactive");
            Check(window.Width == 380 && window.Height == 420 && new WindowLayouts(Path.Combine(directory, "layouts.json")).Get("test", false) == new PopupSize(380, 420), "Window and layout defaults use compact dimensions");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static void Select(HistoryWindow window, ItemSummary row)
    {
        Field(window, "ready", false); ((ListBox)window.FindName("HistoryList")).SelectedItem = row; Field(window, "ready", true);
    }
    private static void CheckShortcutSettings(App app, string directory)
    {
        var savedSettings = app.Settings;
        var savedStore = app.Store;
        var storeField = typeof(App).GetField("<Store>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var shortcutField = typeof(App).GetField("shortcut", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var usableField = typeof(App).GetField("settingsUsable", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var savedShortcut = shortcutField.GetValue(app);
        var savedUsable = usableField.GetValue(app);
        var settingsProperty = typeof(App).GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var temporaryStore = new SettingsStore(Path.Combine(directory, "shortcut-settings.json"));
        var active = new Dictionary<int, Shortcut>();
        var hooks = new List<FakeHook>();
        bool failHook = false;
        using var shortcuts = new GlobalShortcut(_ => { }, (id, value) => active.Add(id, value), id => active.Remove(id), pressed =>
        {
            if (failHook) throw new InvalidOperationException("hook failed");
            var hook = new FakeHook(pressed); hooks.Add(hook); return hook;
        });
        SettingsWindow? settings = null;
        try
        {
            var original = savedSettings with { Shortcut = new(ShortcutModifiers.Alt, 0x56) };
            settingsProperty.SetValue(app, original); storeField.SetValue(app, temporaryStore); shortcutField.SetValue(app, shortcuts);
            shortcuts.Apply(original, () => temporaryStore.Save(original));
            settings = new SettingsWindow(app);
            var main = (TextBox)settings.FindName("ShortcutInput");
            var useWindowsV = (CheckBox)settings.FindName("UseWindowsV");
            var pinned = (TextBox)settings.FindName("PinnedShortcutInput");
            var enabled = (CheckBox)settings.FindName("PinnedShortcutEnabled");
            Check(main.IsEnabled && !pinned.IsEnabled, "Existing settings keep the normal editor enabled and pinned shortcut disabled");
            Check(((ComboBox)settings.FindName("DefaultDateFilter")).SelectedIndex == 0 && !((ComboBox)settings.FindName("AutoDeleteDays")).IsEnabled,
                "History settings default to Today with automatic deletion disabled");
            ((CheckBox)settings.FindName("AutoDeleteEnabled")).IsChecked = true;
            Check(((ComboBox)settings.FindName("AutoDeleteDays")).IsEnabled && ((ComboBox)settings.FindName("AutoDeleteDays")).Items.Count == 4,
                "Automatic deletion exposes exactly the four supported ages when enabled");
            useWindowsV.IsChecked = true;
            Check(!main.IsEnabled && main.Text == "Windows+V", "Windows+V disables custom shortcut editing and displays the effective shortcut");
            Check(active.Count == 0 && app.Settings.UseWindowsV && temporaryStore.Load().UseWindowsV,
                "Enabling Windows+V immediately releases Alt+V and saves the switch before Settings Save");
            Check(!app.Settings.AutoDeleteEnabled && !temporaryStore.Load().AutoDeleteEnabled,
                "Immediate Windows+V save leaves unrelated draft settings unapplied");
            useWindowsV.IsChecked = false; enabled.IsChecked = true;
            Check(main.IsEnabled && main.Text == original.Shortcut.ToString() && pinned.IsEnabled && active.Values.Single() == original.Shortcut,
                "Turning off Windows+V immediately restores the remembered shortcut; pinned editing enables independently");
            failHook = true; useWindowsV.IsChecked = true; failHook = false;
            Check(useWindowsV.IsChecked == false && main.IsEnabled && !app.Settings.UseWindowsV && !temporaryStore.Load().UseWindowsV && active.Values.Single() == original.Shortcut,
                "Failed immediate Windows+V registration restores the switch and retains the current shortcut and preferences");
            string blockedPath = Path.Combine(directory, "blocked-shortcut-settings.json"); Directory.CreateDirectory(blockedPath);
            storeField.SetValue(app, new SettingsStore(blockedPath));
            useWindowsV.IsChecked = true;
            Check(useWindowsV.IsChecked == false && !app.Settings.UseWindowsV && active.Values.Single() == original.Shortcut && hooks.Last().Disposed && !temporaryStore.Load().UseWindowsV,
                "Failed immediate Windows+V persistence disposes its candidate hook and retains the current shortcut and preferences");
            storeField.SetValue(app, temporaryStore);
            useWindowsV.IsChecked = true;
            typeof(SettingsWindow).GetMethod("Populate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(settings, [original]);
            Check(useWindowsV.IsChecked == false && app.Settings.UseWindowsV && temporaryStore.Load().UseWindowsV && active.Count == 0 && !hooks.Last().Disposed,
                "Populating imported or reset preferences does not change the active Windows+V switch before Save");
            useWindowsV.IsChecked = true;
            typeof(SettingsWindow).GetProperty("IsBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, true);
            useWindowsV.IsChecked = false;
            Check(useWindowsV.IsChecked == true && app.Settings.UseWindowsV && active.Count == 0,
                "A busy Settings operation cannot change Windows+V registrations");
            typeof(SettingsWindow).GetProperty("IsBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
            usableField.SetValue(app, false);
            useWindowsV.IsChecked = false;
            Check(useWindowsV.IsChecked == true && app.Settings.UseWindowsV && temporaryStore.Load().UseWindowsV && active.Count == 0,
                "Immediate switch changes cannot overwrite preserved unreadable settings with session defaults");
            usableField.SetValue(app, savedUsable);
            settings.Close(); settings = null;
            Check(app.Settings.UseWindowsV && temporaryStore.Load().UseWindowsV && active.Count == 0,
                "Closing Settings without Save retains the explicitly applied Windows+V switch");
        }
        finally
        {
            if (settings is not null)
            {
                typeof(SettingsWindow).GetProperty("IsBusy", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(settings, false);
                settings.Close();
            }
            settingsProperty.SetValue(app, savedSettings); storeField.SetValue(app, savedStore);
            shortcutField.SetValue(app, savedShortcut); usableField.SetValue(app, savedUsable);
        }
    }

    private static async Task CheckPinnedInvocation(HistoryWindow window, HistoryStore store)
    {
        var search = (TextBox)window.FindName("Search");
        var types = (ComboBox)window.FindName("Types");
        var dates = (ComboBox)window.FindName("Dates");
        Field(window, "ready", false); search.Text = "unrelated search"; types.SelectedIndex = 4; dates.SelectedIndex = 0; Field(window, "ready", true);
        window.SetInvocationMode(false);
        Check(search.Text.Length == 0 && search.Visibility == Visibility.Collapsed && types.SelectedIndex == 4 && dates.SelectedIndex == 0,
            "Ordinary activation shows filters and returns to Today");
        dates.SelectedIndex = 3; window.SetInvocationMode(false);
        Check(dates.SelectedIndex == 0 && ((App)Application.Current).Settings.DefaultDateFilter == 0, "Temporary date changes do not replace the opening preference");
        var app = (App)Application.Current; var original = app.Settings;
        typeof(App).GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, original with { DefaultDateFilter = 1 });
        window.SetInvocationMode(false);
        Check(dates.SelectedIndex == 1 && ((HistoryQuery)Invoke(window, "Query")!).From?.Date == DateTime.Today.AddDays(-1), "A saved opening preference is used on every invocation");
        typeof(App).GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, original);
        var drafts = (DraftStore)typeof(HistoryWindow).GetField("draftStore", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        Guid draft = Guid.NewGuid(); drafts.SetIndividual(draft, "original", "unsaved");
        var pin = ClipboardItem.FromText("Pinned shortcut fixture") with { Created = DateTimeOffset.UtcNow.AddDays(-30), Pinned = true };
        await store.Capture(pin);
        Field(window, "previewVisible", true);
        ((FrameworkElement)window.FindName("PickerPane")).Visibility = Visibility.Collapsed;
        window.SetInvocationMode(true);
        Check(!window.PreviewVisible && ((FrameworkElement)window.FindName("PickerPane")).Visibility == Visibility.Visible,
            "Pinned activation closes compact preview and immediately presents the history list");
        var query = (HistoryQuery)Invoke(window, "Query")!;
        Check(query.Pinned && query.Kind is null && query.From is null && query.To is null && string.IsNullOrEmpty(query.Search) &&
            (await store.Query(query)).Any(item => item.Id == pin.Id), "Pinned shortcut clears stale search, type and date restrictions and includes older pins");
        window.SetInvocationMode(false);
        query = (HistoryQuery)Invoke(window, "Query")!;
        Check(!query.Pinned && window.HasDrafts && drafts.Individual[draft] == "unsaved", "Normal activation exits pinned mode and keeps unsaved drafts");

        var pinned = (ToggleButton)window.FindName("PinnedFilter");
        dates.SelectedIndex = 1;
        pinned.IsChecked = true;
        pinned.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        query = (HistoryQuery)Invoke(window, "Query")!;
        Check(dates.SelectedIndex == 3 && !dates.IsEnabled && query is { Pinned: true, From: null, To: null } &&
            (await store.Query(query)).Any(item => item.Id == pin.Id), "Pinned filter switches to all dates and includes older pins");
        await (Task)Invoke(window, "NavigateHistory", Key.Left)!;
        Check(dates.SelectedIndex == 3, "Date navigation stays on all history while pinned");
        pinned.IsChecked = false;
        pinned.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Check(dates.IsEnabled && dates.SelectedIndex == 1 && ((HistoryQuery)Invoke(window, "Query")!).From?.Date == DateTime.Today.AddDays(-1),
            "Turning pinned off restores the previous date filter");
        window.SetInvocationMode(false);
        drafts.Remove([draft]);
    }

    private static void CheckClipboardMarker()
    {
        byte[] token = Guid.NewGuid().ToByteArray();
        nint marker = GlobalAlloc(2, 32);
        if (marker == 0) throw new System.ComponentModel.Win32Exception();
        try
        {
            nint buffer = NativeMethods.GlobalLock(marker);
            if (buffer == 0) throw new System.ComponentModel.Win32Exception();
            try { Marshal.Copy(token, 0, buffer, token.Length); }
            finally { NativeMethods.GlobalUnlock(marker); }
            Check(ClipboardService.ReadMarkerProblem(marker, token) is null, "Native marker accepts allocator padding");
            Check(ClipboardService.ReadMarkerProblem(marker, Guid.NewGuid().ToByteArray()) == "marker mismatch", "Native marker rejects a different write");
            Check(ClipboardService.ReadMarkerProblem(marker, new byte[checked((int)NativeMethods.GlobalSize(marker) + 1)]) == "marker too short",
                "Native marker never reads past the allocation");
        }
        finally { GlobalFree(marker); }
    }

    private static async Task CheckPasteFallback()
    {
        var item = ClipboardItem.FromText("paste fixture");
        int writes = 0;
        uint current = 44;
        var paste = new PasteCoordinator((_, _, _) => { writes++; return Task.FromResult(44u); }, () => current);
        static void unexpectedDismiss() => throw new InvalidOperationException("The picker dismissed without a destination.");
        string status = await paste.Paste(item, false, unexpectedDismiss);
        Check(writes == 1 && status.Contains("Item copied"), "Unavailable destination leaves the verified copy available");
        current = 45;
        status = await paste.Paste(item, false, unexpectedDismiss);
        Check(writes == 2 && status.Contains("Copy the item again"), "A replaced clipboard is never advertised as ready to paste");

        var error = new ClipboardWriteException("verify: marker mismatch", "Copy verification failed");
        var unsuccessful = new PasteCoordinator((_, _, _) => Task.FromException<uint>(error), () => current);
        try { await unsuccessful.Paste(item, false, unexpectedDismiss); throw new InvalidOperationException("Unverified paste reported success."); }
        catch (ClipboardWriteException observed) when (ReferenceEquals(error, observed)) { Check(true, "Paste reports a write failure before dismissing"); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint memory);

    private static async Task CheckCompactFooter(HistoryWindow window, App app, string directory)
    {
        var root = (FrameworkElement)window.Content; window.Content = null;
        var list = (ListBox)window.FindName("HistoryList"); var originalItems = list.ItemsSource;
        Check(list.FocusVisualStyle is null, "The history list has no outer keyboard focus border");
        var items = Enumerable.Range(0, 50).Select(i => new ItemSummary(Guid.NewGuid(), ItemKind.Text, $"Footer row {i}", DateTimeOffset.Now, "test", false, 20)).ToArray();
        Field(window, "ready", false); list.ItemsSource = items; Field(window, "ready", true);
        using var source = new HwndSource(new HwndSourceParameters("Clipboard footer component") { WindowStyle = unchecked((int)0x80000000), Width = 440, Height = 520 });
        try
        {
            source.RootVisual = root; SizeRoot(root, 440, 520); await Task.Delay(20);
            var footer = (FrameworkElement)window.FindName("Footer"); var up = (Button)window.FindName("ScrollUpButton");
            Check(footer.ActualHeight == 28 && up.Visibility == Visibility.Collapsed && ((FrameworkElement)window.FindName("SelectionActions")).Visibility == Visibility.Collapsed,
                "Footer is a single compact row with scroll and selection actions hidden initially");
            var scroll = Find<ScrollViewer>(list, _ => true)!; scroll.ScrollToBottom(); root.UpdateLayout(); await Task.Delay(20);
            Check(up.Visibility == Visibility.Visible && footer.ActualHeight == 28, "Scrolling down reveals the footer arrow without changing footer height");
            up.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); root.UpdateLayout(); await Task.Delay(20);
            Check(scroll.VerticalOffset == 0 && up.Visibility == Visibility.Collapsed, "Back to top scrolls the list and hides itself at the top");
            list.SelectedItem = items[0];
            await CheckHistoryNavigation(window, root, list, scroll);
            Check(((FrameworkElement)window.FindName("SelectionActions")).Visibility == Visibility.Visible, "Selection actions appear only when an entry is selected");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(items[0]);
            var rightDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent, Source = row };
            Invoke(window, "OnRowRightDown", list, rightDown);
            Check(rightDown.Handled && (Guid?)typeof(HistoryWindow).GetField("rightClickItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) == items[0].Id && ReferenceEquals(list.SelectedItem, items[0]),
                "Right-click row press captures that row without changing the existing selection");
            var pinButton = Find<ToggleButton>(row, _ => true)!;
            rightDown = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent, Source = pinButton };
            Invoke(window, "OnRowRightDown", list, rightDown);
            Check(!rightDown.Handled && typeof(HistoryWindow).GetField("rightClickItem", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is null,
                "Right-clicking a row action button never starts copy-and-close");
            SizeRoot(root, 340, 380);
            Check(footer.ActualHeight == 28 && footer.ActualWidth <= 340, "Footer stays one row at minimum popup dimensions");
            var toolbar = (StackPanel)window.FindName("FilterToolbar");
            var pinned = (ToggleButton)window.FindName("PinnedFilter");
            Check(pinned.TranslatePoint(new Point(pinned.ActualWidth, 0), toolbar).X <= toolbar.ActualWidth + 0.1,
                "The pinned filter fits on the same toolbar row at minimum width");
            await CheckHistoryPageBoundaries(window, app, directory, root, list, scroll);
        }
        finally { source.RootVisual = null; root.Width = root.Height = double.NaN; window.Content = root; list.ItemsSource = originalItems; }
    }

    private static async Task CheckHistoryNavigation(HistoryWindow window, FrameworkElement root, ListBox list, ScrollViewer scroll)
    {
        SizeRoot(root, 380, 413);
        var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
        int clippedIndex = Enumerable.Range(1, list.Items.Count - 1).First(index =>
            list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row &&
            row.TranslatePoint(new Point(0, 0), viewport).Y is var top &&
            top < viewport.ActualHeight && top + row.ActualHeight > viewport.ActualHeight + 0.5);
        Check(typeof(HistoryWindow).GetMethod("NavigateHistory", BindingFlags.Instance | BindingFlags.NonPublic) is not null,
            "The picker provides Ctrl+arrow history navigation");
        Check((bool)Invoke(window, "CanNavigateHistory", Key.Left, ModifierKeys.Control, list)! &&
            !(bool)Invoke(window, "CanNavigateHistory", Key.Down, ModifierKeys.Control, (TextBox)window.FindName("Search"))! &&
            !(bool)Invoke(window, "CanNavigateHistory", Key.Up, ModifierKeys.Control | ModifierKeys.Shift, list)!,
            "Ctrl+arrows preserve normal editing and other modifier combinations");
        await (Task)Invoke(window, "NavigateHistory", Key.Down)!;
        root.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.Background);
        Check(scroll.VerticalOffset == clippedIndex && list.SelectedIndex == clippedIndex,
            "Ctrl+Down starts at the clipped bottom row and makes it active");
        await (Task)Invoke(window, "NavigateHistory", Key.Up)!;
        root.UpdateLayout(); await Dispatcher.Yield(DispatcherPriority.Background);
        Check(scroll.VerticalOffset == 0 && list.SelectedIndex == 0, "Ctrl+Up selects the first row of the previous screenful");

        var dates = (ComboBox)window.FindName("Dates");
        await (Task)Invoke(window, "NavigateHistory", Key.Left)!;
        Check(dates.SelectedIndex == 1, "Ctrl+Left moves from Today to Yesterday");
        await (Task)Invoke(window, "NavigateHistory", Key.Left)!;
        Check(dates.SelectedIndex == 4, "Ctrl+Left moves one more day back");
        await (Task)Invoke(window, "NavigateHistory", Key.Right)!;
        await (Task)Invoke(window, "NavigateHistory", Key.Right)!;
        await (Task)Invoke(window, "NavigateHistory", Key.Right)!;
        Check(dates.SelectedIndex == 0, "Ctrl+Right stops at Today");
        SizeRoot(root, 440, 520);
    }

    private static async Task CheckHistoryPageBoundaries(HistoryWindow window, App app, string directory, FrameworkElement root, ListBox list, ScrollViewer scroll)
    {
        var original = app.History;
        var history = typeof(App).GetProperty("History", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var fixture = new HistoryStore(Path.Combine(directory, "keyboard-history.db"));
        var dates = (ComboBox)window.FindName("Dates");
        var next = (Button)window.FindName("NextPage");
        try
        {
            history.SetValue(app, fixture);
            dates.SelectedIndex = 3;
            var captured = DateTimeOffset.Now;
            for (int i = 0; i < Limits.PageSize; i++)
                await fixture.Capture(ClipboardItem.FromText($"Keyboard history row {i}") with { Created = captured.AddSeconds(-i) });

            await (Task)Invoke(window, "Load", 0, false, false, false)!;
            root.UpdateLayout();
            scroll.ScrollToBottom();
            root.UpdateLayout();
            await (Task)Invoke(window, "NavigateHistory", Key.Down)!;
            Check(list.Items.Count == Limits.PageSize && !next.IsEnabled,
                "Ctrl+Down at the end of an exactly full last page keeps the results visible");

            var older = ClipboardItem.FromText("Keyboard history overflow") with { Created = captured.AddDays(-1) };
            await fixture.Capture(older);
            await (Task)Invoke(window, "Load", 0, false, false, false)!;
            root.UpdateLayout();
            scroll.ScrollToBottom();
            root.UpdateLayout();
            await (Task)Invoke(window, "NavigateHistory", Key.Down)!;
            root.UpdateLayout();
            Check(list.Items.Count == 1 && ((ItemSummary)list.SelectedItem).Id == older.Id && scroll.VerticalOffset == 0,
                "Ctrl+Down selects the first item of the next stored page");
            await (Task)Invoke(window, "NavigateHistory", Key.Up)!;
            root.UpdateLayout();
            Check(list.Items.Count == Limits.PageSize && scroll.VerticalOffset > 0 && scroll.VerticalOffset == scroll.ScrollableHeight &&
                list.SelectedIndex == (int)scroll.VerticalOffset, "Ctrl+Up selects the first visible item at the bottom of the previous stored page");
        }
        finally
        {
            history.SetValue(app, original);
            window.SetInvocationMode(false);
        }
    }

    private static async Task CheckSearchToolbar(HistoryWindow window)
    {
        var toolbar = (StackPanel)window.FindName("FilterToolbar");
        var search = (TextBox)window.FindName("Search");
        var open = (Button)window.FindName("OpenSearchButton");
        var close = (Button)window.FindName("CloseSearchButton");
        var dates = (ComboBox)window.FindName("Dates");
        var types = (ComboBox)window.FindName("Types");
        var pinned = (ToggleButton)window.FindName("PinnedFilter");
        Check(toolbar is not null && open is not null && close is not null && pinned is not null,
            "Compact filter toolbar exists with icon controls for search and pins");
        Check(toolbar!.Children[0] == open && toolbar.Children[1] == dates && toolbar.Children[2] == types &&
            toolbar.Children[4] == window.FindName("NextDay") && toolbar.Children[5] == pinned,
            "Search is first and the day arrows are immediately before the pinned filter");
        dates.SelectedIndex = 1; types.SelectedIndex = 2; pinned!.IsChecked = true;
        Check(toolbar!.Visibility == Visibility.Visible && search.Visibility == Visibility.Collapsed,
            "Filters show by default with the search field collapsed");
        open!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        search.Text = "checklist";
        Check(toolbar.Visibility == Visibility.Collapsed && search.Visibility == Visibility.Visible,
            "Opening search replaces the filter toolbar");
        close!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Dispatcher.Yield();
        Check(toolbar.Visibility == Visibility.Visible && search.Visibility == Visibility.Collapsed && search.Text.Length == 0 &&
            dates.SelectedIndex == 1 && types.SelectedIndex == 2 && pinned.IsChecked == true,
            "Closing search clears the query and restores the selected filters");
        types.SelectedIndex = 0; pinned.IsChecked = false; window.SetInvocationMode(false);
    }

    private sealed class FakeHook(Action pressed) : IDisposable
    {
        internal bool Disposed;
        internal void Press() => pressed();
        public void Dispose() => Disposed = true;
    }

    private static void CheckShortcuts()
    {
        var active = new Dictionary<int, Shortcut>();
        var hooks = new List<FakeHook>();
        var presses = new List<bool>();
        Shortcut? conflict = null; bool failHook = false;
        using var shortcuts = new GlobalShortcut(presses.Add,
            (id, value) => { if (value == conflict) throw new InvalidOperationException("conflict"); active.Add(id, value); },
            id => active.Remove(id), pressed => { if (failHook) throw new InvalidOperationException("hook failed"); var hook = new FakeHook(pressed); hooks.Add(hook); return hook; });
        var original = new AppSettings { PinnedShortcutEnabled = true };
        shortcuts.Apply(original, () => { });
        var snapshot = active.ToDictionary();
        int mainId = active.Single(pair => pair.Value == original.Shortcut).Key;
        int pinnedId = active.Single(pair => pair.Value == original.PinnedShortcut).Key;
        shortcuts.Dispatch(mainId); shortcuts.Dispatch(pinnedId);
        Check(presses.SequenceEqual(new[] { false, true }), "Main and pinned registrations dispatch distinct modes");
        var changed = original with { Shortcut = new(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x41), PinnedShortcut = new(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x42) };
        conflict = changed.PinnedShortcut;
        try { shortcuts.Apply(changed, () => throw new Exception("must not persist")); throw new Exception("Conflict accepted"); }
        catch (InvalidOperationException) { }
        Check(active.Count == snapshot.Count && snapshot.All(pair => active.GetValueOrDefault(pair.Key) == pair.Value),
            "Second-shortcut conflict rolls back the first candidate and retains both previous registrations");
        conflict = null;
        try { shortcuts.Apply(changed, () => throw new IOException("save failed")); throw new Exception("Failed save accepted"); }
        catch (IOException) { }
        Check(active.Count == snapshot.Count && snapshot.All(pair => active.GetValueOrDefault(pair.Key) == pair.Value),
            "Failed persistence retains both original shortcuts");
        failHook = true;
        try { shortcuts.Apply(changed with { UseWindowsV = true }, () => { }); throw new Exception("Failed hook accepted"); }
        catch (InvalidOperationException) { }
        Check(active.Count == snapshot.Count && snapshot.All(pair => active.GetValueOrDefault(pair.Key) == pair.Value) && shortcuts.Dispatch(mainId),
            "Failed Windows+V installation rolls back a new pinned registration and preserves the original shortcuts");
        failHook = false;
        try { shortcuts.Apply(original with { UseWindowsV = true }, () => throw new IOException("save failed")); throw new Exception("Failed hook save accepted"); }
        catch (IOException) { }
        Check(hooks.Single().Disposed && active.Count == 2, "Failed Windows+V save disposes the candidate hook and keeps current registrations");
        shortcuts.Apply(original with { UseWindowsV = true }, () => Check(active.ContainsKey(mainId), "Old main shortcut stays registered until Windows+V settings are saved"));
        Check(active.Count == 1 && active.ContainsKey(pinnedId), "Windows+V replaces only the main shortcut");
        int before = presses.Count; hooks.Last().Press();
        Check(presses.Count == before + 1 && !presses.Last(), "Active Windows+V hook opens normal history");
        var oldHook = hooks.Last();
        try { shortcuts.Apply(changed, () => throw new IOException("save failed")); throw new Exception("Failed disable accepted"); }
        catch (IOException) { }
        before = presses.Count; oldHook.Press();
        Check(!oldHook.Disposed && presses.Count == before + 1 && active.Count == 1 && active.ContainsKey(pinnedId),
            "Failed save while disabling Windows+V keeps the active hook and original pinned shortcut");
        shortcuts.Apply(original, () => { });
        before = presses.Count; oldHook.Press();
        Check(oldHook.Disposed && presses.Count == before && active.Count == 2, "Turning off Windows+V restores the custom shortcut and ignores stale hook callbacks");
        shortcuts.Apply(original with { Shortcut = original.PinnedShortcut, PinnedShortcut = original.Shortcut }, () => { });
        Check(active.Count == 2, "Swapping main and pinned combinations reuses existing registrations without a false conflict");
        shortcuts.Apply(original with { PinnedShortcutEnabled = false }, () => { });
        Check(active.Count == 1 && active.Values.Single() == original.Shortcut, "Disabling pinned shortcut unregisters only its shortcut");
        shortcuts.Dispose();
        Check(active.Count == 0, "Shortcut disposal releases every registration");
        Check(WindowsVShortcut.Matches(true, false, false, false) && !WindowsVShortcut.Matches(false, false, false, false) &&
            !WindowsVShortcut.Matches(true, true, false, false) && !WindowsVShortcut.Matches(true, false, true, false) && !WindowsVShortcut.Matches(true, false, false, true),
            "Windows+V requires the exact modifiers and leaves other combinations alone");
    }

    private static void Field(HistoryWindow window, string name, object value) => typeof(HistoryWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    private static object? Invoke(HistoryWindow window, string name, params object?[] args) => typeof(HistoryWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.Invoke(window, args);
    private static Task Preview(HistoryWindow window) => (Task)Invoke(window, "PreviewSelection")!;
    private static async Task CheckPreviewPaneSizing(HistoryWindow window)
    {
        var root = (FrameworkElement)window.Content; window.Content = null;
        var panel = (FrameworkElement)window.FindName("PickerPane");
        var history = (FrameworkElement)window.FindName("HistoryPanel");
        var preview = (FrameworkElement)window.FindName("PreviewPanel");
        var editor = (TextBox)window.FindName("Editor");
        ((FrameworkElement)window.FindName("EmptyState")).Visibility = Visibility.Collapsed;
        using var source = new HwndSource(new HwndSourceParameters("Clipboard fixed-list component") { WindowStyle = unchecked((int)0x80000000), Width = 1000, Height = 700 });
        try
        {
            source.RootVisual = root;
            SizeRoot(root, 380, 420);
            double width = panel.ActualWidth, height = panel.ActualHeight;
            double historyHeight = history.ActualHeight;
            var list = (ListBox)window.FindName("HistoryList");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            double rowWidth = row.ActualWidth, rowHeight = row.ActualHeight;
            await (Task)Invoke(window, "SetPreview", true)!;
            var requested = window.SizeForMode(WindowLayouts.DefaultListSize);
            SizeRoot(root, (int)requested.Width, (int)requested.Height);
            Check(Math.Abs(panel.ActualWidth - width) < 0.1 && Math.Abs(panel.ActualHeight - height) < 0.1 &&
                Math.Abs(history.ActualHeight - historyHeight) < 0.1 &&
                Math.Abs(row.ActualWidth - rowWidth) < 0.1 && Math.Abs(row.ActualHeight - rowHeight) < 0.1,
                "Opening preview preserves the actual list and item dimensions");
            Check(Math.Abs(preview.ActualWidth - width) < 0.1 && Math.Abs(preview.ActualHeight - height) < 0.1 &&
                Math.Abs(preview.TranslatePoint(new Point(0, 0), root).Y - panel.TranslatePoint(new Point(0, 0), root).Y) < 0.1,
                "Preview starts at the top beside an equal-width, equal-height picker pane");
            editor.Text = "Release checklist";
            root.UpdateLayout();
            var firstLine = editor.GetRectFromCharacterIndex(0);
            Check(!firstLine.IsEmpty && firstLine.Top >= 0 && firstLine.Top < 24 && firstLine.Left >= 0 && firstLine.Left < 24,
                $"The editable text begins in the top left of the preview (first line {firstLine}, editor {editor.ActualWidth} × {editor.ActualHeight}, {editor.Visibility})");
            double previewWidth = preview.ActualWidth, previewHeight = preview.ActualHeight;
            SizeRoot(root, 1000, 700);
            Check(Math.Abs(panel.ActualWidth - width) < 0.1 && Math.Abs(panel.ActualHeight - height) < 0.1 &&
                preview.ActualWidth > previewWidth && preview.ActualHeight > previewHeight,
                "Additional window width and height grow the preview while the list stays fixed");
            SizeRoot(root, (int)requested.Width, 380);
            Check(panel.ActualHeight <= ((FrameworkElement)window.FindName("ContentGrid")).ActualHeight + 0.1,
                "A physically shorter working area cannot make the fixed list overflow its content area");
            SizeRoot(root, (int)requested.Width, (int)requested.Height);
            Check(Math.Abs(panel.ActualHeight - height) < 0.1, "Restoring available height restores the captured list height");
            SizeRoot(root, 380, 420);
            Check(panel.Visibility == Visibility.Collapsed, "Screen-edge single-pane fallback does not compress the list");
            SizeRoot(root, (int)requested.Width, (int)requested.Height);
            Check(panel.Visibility == Visibility.Visible && Math.Abs(panel.ActualWidth - width) < 0.1 && Math.Abs(panel.ActualHeight - height) < 0.1,
                "Returning from compact preview restores the same list dimensions");
            await (Task)Invoke(window, "SetPreview", false)!; SizeRoot(root, 380, 420);
            Check(Math.Abs(panel.ActualWidth - width) < 0.1 && Math.Abs(panel.ActualHeight - height) < 0.1,
                "Closing preview restores the unchanged standalone list");
            window.Width = 600; window.Height = 750;
            SizeRoot(root, 600, 750); width = panel.ActualWidth; height = panel.ActualHeight;
            await (Task)Invoke(window, "SetPreview", true)!;
            requested = window.SizeForMode(new PopupSize(600, 750));
            SizeRoot(root, (int)Math.Ceiling(requested.Width), (int)Math.Ceiling(requested.Height));
            Check(panel.Visibility == Visibility.Visible && Math.Abs(panel.ActualWidth - width) < 0.1 && Math.Abs(preview.ActualWidth - width) < 0.1,
                "A custom wider list opens an equally wide preview");
            Check(Math.Abs(requested.Height - 750) <= 1 && Math.Abs(panel.ActualHeight - height) <= 1 &&
                Math.Abs(preview.ActualHeight - height) <= 1,
                $"A tall list opens a preview at the same height (requested {requested.Height}, standalone {height}, split {panel.ActualHeight}, preview {preview.ActualHeight})");
            window.Dismiss();
            window.PrepareForOpen(new PopupSize(600, 750));
            var reopened = window.SizeForMode(new PopupSize(600, 750));
            Check(reopened == requested, "Reopening with preview active uses the same fixed-list size requirements");
            await (Task)Invoke(window, "SetPreview", false)!; SizeRoot(root, 440, 520);
        }
        finally { source.RootVisual = null; root.Width = root.Height = double.NaN; window.Width = 380; window.Height = 420; window.Content = root; }
    }
    private static void SizeRoot(FrameworkElement root, int width, int height)
    {
        root.Width = width; root.Height = height; root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
    }
    private static void CheckNativeResize()
    {
        var info = new NativeMethods.MonitorInfo { Size = Marshal.SizeOf<NativeMethods.MonitorInfo>(), Device = "" };
        if (!NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromPoint(new NativeMethods.Point(), 2), ref info)) throw new Exception("Test monitor unavailable");
        using var source = new HwndSource(new HwndSourceParameters("Clipboard anchored resize component")
        {
            WindowStyle = unchecked((int)0x80000000), PositionX = info.Work.Left + 12, PositionY = info.Work.Top + 12,
            Width = Math.Min(440, info.Work.Right - info.Work.Left - 24), Height = Math.Min(400, info.Work.Bottom - info.Work.Top - 24)
        });
        var sizes = new List<(int Width, int Height)>();
        source.AddHook((nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
        {
            if (message == 0x0005) sizes.Add(((int)((long)lParam & 0xffff), (int)(((long)lParam >> 16) & 0xffff)));
            return 0;
        });
        if (!NativeMethods.GetWindowRect(source.Handle, out var before)) throw new Exception("Test window unavailable");
        PopupPlacement.Resize(source.Handle, 840, 520);
        if (!NativeMethods.GetWindowRect(source.Handle, out var expanded)) throw new Exception("Expanded window unavailable");
        Check(expanded.Left == before.Left && expanded.Top == before.Top, "Native detail expansion preserves the existing HWND position");
        PopupPlacement.Resize(source.Handle, 440, 520);
        if (!NativeMethods.GetWindowRect(source.Handle, out var closed)) throw new Exception("Closed-detail window unavailable");
        Check(closed.Left == before.Left && closed.Top == before.Top, "Native detail collapse preserves the existing HWND position");
        Check(sizes.Count > 0 && sizes.All(size => size.Width > 1 && size.Height > 1), "Detail resizing never makes an intermediate 1-by-1 layout pass");
    }
    private static void CheckRowPinHit(HistoryWindow window, Guid id)
    {
        var root = (FrameworkElement)window.Content; window.Content = null;
        using var source = new HwndSource(new HwndSourceParameters("Clipboard row-pin component") { WindowStyle = unchecked((int)0x80000000), Width = 440, Height = 520 });
        try
        {
            source.RootVisual = root; root.Measure(new Size(440, 520)); root.Arrange(new Rect(0, 0, 440, 520)); root.UpdateLayout();
            var button = Find<ToggleButton>(root, item => item.Tag is Guid tag && tag == id) ?? throw new Exception("Row pin was not realized");
            var hitTest = typeof(HistoryWindow).GetMethod("ClickedHistoryRow", BindingFlags.Static | BindingFlags.NonPublic)!;
            var child = VisualTreeHelper.GetChild(button, 0);
            Check(hitTest.Invoke(null, [child]) is null, "A realized selected row's pin-button content is excluded from paste hits");
            var row = ((ListBox)window.FindName("HistoryList")).ItemContainerGenerator.ContainerFromItem(((ListBox)window.FindName("HistoryList")).SelectedItem);
            Check(row is ListBoxItem && ReferenceEquals(hitTest.Invoke(null, [row]), row), "Ordinary selected row hits remain eligible for paste");
        }
        finally { source.RootVisual = null; window.Content = root; }
    }
    private static T? Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        if (root is T item && match(item)) return item;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Find(VisualTreeHelper.GetChild(root, i), match) is { } found) return found;
        return null;
    }
    private static async Task WaitFor(Func<bool> complete)
    {
        var timeout = DateTime.UtcNow.AddSeconds(5);
        while (!complete()) { if (DateTime.UtcNow > timeout) throw new TimeoutException("Offscreen thumbnail did not complete"); await Task.Delay(10); }
    }
    private static async Task RenderExamples(HistoryWindow window, Guid imageId)
    {
        var root = (FrameworkElement)window.Content; window.Content = null;
        root.SetValue(TextElement.ForegroundProperty, window.Foreground);
        root.SetValue(TextElement.FontFamilyProperty, window.FontFamily);
        ((FrameworkElement)window.FindName("EmptyState")).Visibility = Visibility.Collapsed;
        using var source = new HwndSource(new HwndSourceParameters("Clipboard offscreen render") { WindowStyle = unchecked((int)0x80000000), Width = 440, Height = 520 });
        try
        {
            source.RootVisual = root;
            Render(root, 440, 440, "image-preview.png");
            Field(window, "previewVisible", false); ((FrameworkElement)window.FindName("PreviewPanel")).Visibility = Visibility.Collapsed; Invoke(window, "LayoutPreview");
            Render(root, 440, 520, "compact-list.png");
            await WaitFor(() => Images(root).Any(image => HistoryThumbnail.GetItem(image)?.Id == imageId && image.Source is not null));
            Render(root, 440, 520, "compact-list.png");
            await (Task)Invoke(window, "SetPreview", true)!;
            Render(root, 840, 520, "split-preview.png");
            await WaitFor(() => Images(root).Any(image => HistoryThumbnail.GetItem(image)?.Id == imageId && image.Source is not null));
            Render(root, 840, 520, "split-preview.png");
            Render(root, 1040, 650, "wide-preview.png");
            await (Task)Invoke(window, "SetPreview", false)!;
            Render(root, 340, 380, "small-list.png");
            Field(window, "previewVisible", true); ((FrameworkElement)window.FindName("PreviewPanel")).Visibility = Visibility.Visible; Invoke(window, "LayoutPreview");
        }
        finally { source.RootVisual = null; window.Content = root; }
    }
    private static IEnumerable<Image> Images(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Image image) yield return image;
            foreach (var nested in Images(child)) yield return nested;
        }
    }
    private static void Render(FrameworkElement root, int width, int height, string name)
    {
        SizeRoot(root, width, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(renderDirectory!, name)); encoder.Save(output);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine($"PASS: {message}"); checks++; }
    private static byte[] CreatePng(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 180; pixels[i + 1] = 110; pixels[i + 2] = 40; pixels[i + 3] = 255; }
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var output = new MemoryStream(); encoder.Save(output); return output.ToArray();
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint size, nint output, uint outputSize, out uint returned, nint overlapped);
    private static void CreateJunction(string path, string destination)
    {
        Directory.CreateDirectory(path);
        byte[] substitute = Encoding.Unicode.GetBytes(@"\??\" + destination), print = Encoding.Unicode.GetBytes(destination);
        byte[] data = new byte[16 + substitute.Length + 2 + print.Length + 2];
        BitConverter.GetBytes(0xA0000003u).CopyTo(data, 0); BitConverter.GetBytes((ushort)(data.Length - 8)).CopyTo(data, 4);
        BitConverter.GetBytes((ushort)substitute.Length).CopyTo(data, 10); BitConverter.GetBytes((ushort)(substitute.Length + 2)).CopyTo(data, 12); BitConverter.GetBytes((ushort)print.Length).CopyTo(data, 14);
        substitute.CopyTo(data, 16); print.CopyTo(data, 18 + substitute.Length);
        using var handle = CreateFile(path, 0x40000000, 7, 0, 3, 0x02200000, 0);
        if (!DeviceIoControl(handle, 0x000900A4, data, (uint)data.Length, 0, 0, out _, 0)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }
}
