"""Builds a test copy of the desktop app that runs on this PC apart from the installed one. Call alerts go to calls.log."""
import os, subprocess
from pathlib import Path
A = Path(__file__).resolve().parents[2]/"artifacts"; D = A/"tmp/desk"; T = A/"toolchain"
subprocess.run(["robocopy", str(A.parent/"src"), str(D), "/MIR", "/XD", "bin", "obj", "/NFL", "/NDL", "/NJH", "/NJS", "/NP"], stdout=subprocess.DEVNULL)
def patch(f, *reps):
    p = D/"Sefirah"/f; s = p.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    for a, b in reps: assert s.count(a) == 1, (f, a, s.count(a)); s = s.replace(a, b)
    p.write_text(s, encoding="utf-8")
# Its own identity, and so its own data.
patch("Package.appxmanifest", ('Name="Sefirah.Bluetooth.Local" Publisher="CN=Sefirah Local"', 'Name="Sefirah.E2E" Publisher="CN=SefirahE2E"'))
# Screenshots show the app as it looks on a normal connection, without the welcome pages.
patch("App.xaml.cs", ('LocalSettings.Values["HasCompletedOnboarding"] == null;', 'LocalSettings.Values["HasCompletedOnboarding"] == null && Environment.GetEnvironmentVariable("SEFIRAH_DEMO") is null;'))
patch("Data/Models/PairedDevice.cs", ("Connected when IsOnRelay =>", 'Connected when IsOnRelay && Environment.GetEnvironmentVariable("SEFIRAH_DEMO") is null =>'))
patch("Services/Socket/MobileRelay.cs", ('uri.Scheme != "wss"', 'uri.Scheme is not ("wss" or "ws")'))
patch("Services/NetworkService.cs", ("Enumerable.Range(5150, 20)", "Enumerable.Range(5250, 20)"))  # Apart from the installed app.
patch("Services/Socket/BluetoothLink.cs", ("""        await Task.CompletedTask;
        yield break;
""", """        // Stands in for the Bluetooth radio.
        var socket = new System.Net.Sockets.TcpClient();
        try { await socket.ConnectAsync("127.0.0.1", 18790, cancellationToken); }
        catch (System.Net.Sockets.SocketException) { yield break; }
        yield return new Link(socket.GetStream(), socket.GetStream(), socket);
"""))
patch("Platforms/Desktop/Program.cs", (".UseX11()", ".UseWin32().UseX11()"))
log = 'System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("CALL_LOG")!, %s + "\\n");'
patch("Services/DiscoveryService.cs", ("    public async Task StartDiscoveryAsync()\n    {\n", "    public async Task StartDiscoveryAsync()\n    {\n        if (DateTime.Now.Year > 0) return; // Not seen by the installed app or by phones nearby.\n"))
patch("Services/Settings/GeneralSettingsService.cs", ("get => Get(Constants.UserEnvironmentPaths.DownloadsPath);", 'get => Environment.GetEnvironmentVariable("CALL_LOG") + ".saved";'))
patch("Views/WindowViews/CallWindow.xaml.cs", ("        Activate();\n", "        Activate();\n        AppWindow.Move(new PointInt32 { X = -6000, Y = -6000 });\n"))
patch("Features/CallFeature.cs",
  ("                UpdateActiveCallWindowSize();\n            }\n            catch", "                " + log % '$"WINDOW|{newSession.CallerHeadline}|{newSession.AudioRouteButtonText}|hold {newSession.CanToggleHold}|mute {newSession.CanToggleMute}"' + "\n                UpdateActiveCallWindowSize();\n            }\n            catch"),
  ("            ActiveCallWindow?.Close();\n", "            ActiveCallWindow?.Close();\n            " + log % '"CLOSED"' + "\n"))
patch("ViewModels/CallSessionViewModel.cs", ("        InitializeTimer();\n\n", "        InitializeTimer();\n        " + log % '$"STATUS|{PhoneCall.Status}|{StatusText}"' + "\n\n"))
patch("Platforms/Desktop/Services/NotificationHandler.cs",
  ("(string DeviceId, string PhoneNumber)? ringingCall = null)\n    {\n", "(string DeviceId, string PhoneNumber)? ringingCall = null)\n    {\n" + log % '$"SHOW|{callState}|{title}|{text}|{(ringingCall is null ? "" : "buttons")}"'
   + '''
        if (ringingCall is { } ring && Environment.GetEnvironmentVariable("CALL_LOG") is { } path && System.IO.File.Exists(path + ".click"))
        {
            var action = Enum.Parse<Sefirah.Data.Enums.CallActionType>(System.IO.File.ReadAllText(path + ".click"));
            System.IO.File.Delete(path + ".click");
            _ = Task.Delay(500).ContinueWith(_ => Ioc.Default.GetRequiredService<ICallFeature>().ControlRemoteCallAsync(ring.DeviceId, ring.PhoneNumber, action));
        }
'''),
  ("    public async Task RemoveNotificationByTag(string? notificationKey)\n    {\n", "    public async Task RemoveNotificationByTag(string? notificationKey)\n    {\n" + log % '$"REMOVE|{notificationKey}"' + "\n"))
patch("Services/NetworkService.MobileRelay.cs", ("            logger.Debug($\"{kind} link ended ({ex.GetType().Name})\");", "            logger.Warn(\"LINK ENDED \" + kind + \" \" + ex.Message);"),
  ("            attempts.Add(key,", "            logger.Warn(\"LINK START \" + key);\n            attempts.Add(key,"), ("            if (!attempt.Connection.IsCompleted) continue;\n", "            if (!attempt.Connection.IsCompleted) continue;\n            logger.Warn(\"LINK DONE \" + key);\n"),
  ("        var devices = await App", """        // Not on the screen of whoever is using this PC.
        App.MainWindow.DispatcherQueue.TryEnqueue(() => App.MainWindow.AppWindow.Move(new Windows.Graphics.PointInt32 { X = -6000, Y = -6000 }));
        // Test hook: a copied image, as the clipboard itself belongs to whoever is using this PC.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".image" is var image && System.IO.File.Exists(image))
        {
            var bytes = System.IO.File.ReadAllBytes(image);
            System.IO.File.Delete(image);
            App.MainWindow.DispatcherQueue.TryEnqueue(() => _ = ((Sefirah.Features.ClipboardFeature)Ioc.Default.GetRequiredService<IClipboardFeature>()).SendImageAsync(bytes, "image/png", [PairedDevices[0]], false));
        }
        // Test hook: the photos page.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".photos" is var photos && System.IO.File.Exists(photos))
        {
            var command = System.IO.File.ReadAllText(photos).Split(' ');
            System.IO.File.Delete(photos);
            App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                var page = Ioc.Default.GetRequiredService<Sefirah.ViewModels.PhotosViewModel>();
                if (command[0] == "page") page.OnPageOpened();
                if (command[0] == "leave") page.OnPageClosed();
                if (command[0] == "open") page.Open(page.Photos[int.Parse(command[1])]);
                if (command[0] == "save") page.SaveCommand.Execute(null);
                System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("CALL_LOG")!, $"PHOTOS|{page.Photos.Count}|{page.Photos.Count(p => p.Thumbnail is not null)}|{page.Message}|{page.Selected?.Info.Name}|{!page.IsViewerLoading && page.ViewerImage is not null}|{page.ViewerStatus}|{page.SaveText}\\n");
            });
        }
        // Test hook: the call window's buttons.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".window" is var button && System.IO.File.Exists(button))
        {
            var name = System.IO.File.ReadAllText(button);
            System.IO.File.Delete(button);
            App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                var call = Ioc.Default.GetRequiredService<ICallFeature>().PrimaryCall!;
                if (name == "Mute") call.ToggleMuteCommand.Execute(null); else call.EndCallCommand.Execute(null);
            });
        }
        // Test hook: the dialer.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".dial" is var dial && System.IO.File.Exists(dial))
        {
            var number = System.IO.File.ReadAllText(dial);
            System.IO.File.Delete(dial);
            App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                var page = Ioc.Default.GetRequiredService<Sefirah.ViewModels.CallsPageViewModel>();
                System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("CALL_LOG")!, $"DIALER|{page.ShowDialer}|{page.ShowCallingUnsupportedPanel}\\n");
                page.PhoneNumber = number;
                _ = page.DialAsync();
                _ = page.DialAsync();
            });
        }
        // Test hook: the call history.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".history" is var history && System.IO.File.Exists(history))
        {
            System.IO.File.Delete(history);
            App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                var logs = Ioc.Default.GetRequiredService<Sefirah.ViewModels.CallsPageViewModel>().CallLogs;
                System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("CALL_LOG")!, "HISTORY|" + string.Join(",", logs.Select(l => l.CallContact.DisplayName)) + "\\n");
            });
        }
        // Test hook: screenshots of a window, or switching pages for them.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".shot" is var shot && System.IO.File.Exists(shot))
        {
            var request = System.IO.File.ReadAllText(shot).Split('|');
            System.IO.File.Delete(shot);
            App.MainWindow.DispatcherQueue.TryEnqueue(async () =>
            {
                void Log(string text) => System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("CALL_LOG")!, "SHOT|" + text + "\\n");
                try
                {
                    static T? Find<T>(DependencyObject root) where T : class
                    {
                        if (root is T found) return found;
                        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                            if (Find<T>(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
                        return null;
                    }
                    var callWindow = typeof(Sefirah.Features.CallFeature).GetProperty("ActiveCallWindow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .GetValue(Ioc.Default.GetRequiredService<ICallFeature>()) as Window;
                    switch (request[0])
                    {
                        case "page":
                            Find<Sefirah.Views.MainPage>(App.MainWindow.Content)!.NavigateToPage(request[1]);
                            Log("page");
                            break;
                        case "conv":
                            var messages = Ioc.Default.GetRequiredService<Sefirah.ViewModels.MessagesViewModel>();
                            messages.SelectedConversation = messages.Conversations.First(c => c.ThreadId == long.Parse(request[1]));
                            Log("conv");
                            break;
                        case "size":
                            (request.Length > 3 && request[3] == "call" ? callWindow!.AppWindow : App.MainWindow.AppWindow).Resize(new Windows.Graphics.SizeInt32 { Width = int.Parse(request[1]), Height = int.Parse(request[2]) });
                            Log("size");
                            break;
                        case "save":
                            var element = (request[2] == "call" ? callWindow!.Content : App.MainWindow.Content)!;
                            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
                            await bitmap.RenderAsync(element);
                            var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(await bitmap.GetPixelsAsync());
                            using (var image = new SkiaSharp.SKBitmap(bitmap.PixelWidth, bitmap.PixelHeight, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul))
                            {
                                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, image.GetPixels(), pixels.Length);
                                using var file = System.IO.File.Create(request[1]);
                                image.Encode(file, SkiaSharp.SKEncodedImageFormat.Png, 100);
                            }
                            Log($"saved|{bitmap.PixelWidth}|{bitmap.PixelHeight}|{element.XamlRoot?.RasterizationScale}");
                            break;
                    }
                }
                catch (Exception ex)
                {
                    Log("error|" + ex.ToString().Replace("\\n", " "));
                }
            });
        }
        // Test hook: the reconnect button.
        if (Environment.GetEnvironmentVariable("CALL_LOG") + ".refresh" is var refresh && System.IO.File.Exists(refresh))
        {
            System.IO.File.Delete(refresh);
            Connect(PairedDevices[0]);
        }
        var devices = await App"""))
env = dict(os.environ, DOTNET_ROOT=str(T/"dotnet"), NUGET_PACKAGES=str(T/"nuget"), DOTNET_CLI_TELEMETRY_OPTOUT="1")
r = subprocess.run([T/"dotnet/dotnet.exe", "build", "Sefirah/Sefirah.csproj", "-c", "Debug", "-f", "net10.0-desktop", "-p:UseAppHost=false", "-o", str(A/"tmp/deskout"), "--nologo", "-v", "q", "-clp:ErrorsOnly;Summary"], cwd=D, env=env, capture_output=True, text=True)
print("\n".join(sorted(set(l[:260] for l in r.stdout.splitlines() if "error" in l.lower())))); raise SystemExit(r.returncode)
