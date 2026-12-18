using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MingCleanUp.Review;

namespace MingCleanUp.ReviewChecks;

internal static class Program
{
    private static readonly ReviewRow[] Rows =
    [
        new("seen", @"D:\合成工程\preview\可重建预览.png", 1024, "日常生成的预览稿"),
        new("hidden", $@"D:\合成资料\{new string('长', 85)}\个人稿件.txt", 2048, "仅核对文件信息",
            @"D:\合成资料\已保留的稿件.txt", Hidden: true, Personal: true)
    ];

    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        string work = Path.Combine(AppContext.BaseDirectory, "review-checks-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (args is ["--read-choice", var preferences, var disposition])
            {
                CheckChoiceFromNewProcess(preferences, disposition);
                return 0;
            }

            string choice = Path.Combine(work, "preferences");
            bool capture = args.Contains("--capture");
            DefaultAndWithdrawal(choice, capture);
            StandardWidthDisplay(choice, capture);
            RememberIsolationAndClear(choice);
            CancelAndAcceptPermanent(choice);
            PurgeOnlyPreservesChoice(choice);
            CorruptionAndWriteFailure(choice);
            EmptySelection(choice);
            Console.WriteLine("Review checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            string preferences = Path.Combine(work, "preferences");
            if (Directory.Exists(preferences))
            {
                File.Delete(PreferencePath(preferences));
                Directory.Delete(preferences);
            }
            if (Directory.Exists(work))
                Directory.Delete(work);
            app.Shutdown();
        }
    }

    private static void DefaultAndWithdrawal(string preferences, bool capture)
    {
        var review = NewReview(preferences);
        review.Width = 590;
        review.Height = 490;
        bool? accepted = RunHidden(review, () =>
        {
            Check(review.UseIsolation && !review.RememberChoice, "Fresh profiles default to isolation.");
            Check(Find<Border>(review, "HiddenNotice").IsVisible, "Pending filtered-out files are announced.");
            Check(Find<TextBox>(review, "SourcePath").Text == Rows[1].Path, "The full long source path is available.");
            Check(Find<TextBox>(review, "KeepPath").Text == Rows[1].KeepPath, "The retained copy is visible in the evidence pane.");

            var isolate = Find<CheckBox>(review, "IsolateOption");
            var remember = Find<CheckBox>(review, "RememberOption");
            var layout = Find<Grid>(review, "ReviewLayout");
            var isolatePoint = isolate.TranslatePoint(new Point(0, 0), layout);
            var rememberPoint = remember.TranslatePoint(new Point(0, 0), layout);
            Check(Math.Abs(isolatePoint.Y - rememberPoint.Y) < 1 && rememberPoint.X > isolatePoint.X,
                "Disposition and remember controls are adjacent in a narrow window.");
            Check(layout.ActualWidth > 500 && Find<Button>(review, "ConfirmButton").IsVisible,
                "The narrow window leaves the confirmation accessible.");
            if (capture)
            {
                Capture(layout, 96, "review-narrow-96.png");
                Capture(layout, 120, "review-narrow-120.png");
            }

            Check(!Find<Button>(review, "ConfirmButton").IsDefault, "The first dialog has no implicit Enter action.");
            var list = Find<ListBox>(review, "ReviewList");
            list.SelectedIndex = 1;
            Check(Find<TextBlock>(review, "SelectionCount").Text.Contains("2 项"), "Changing the inspected row leaves the disposition set intact.");
            list.SelectedIndex = 0;
            var hiddenRow = GetListRow(list, 0);
            var space = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(hiddenRow), 0, Key.Space)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            hiddenRow.RaiseEvent(space);
            Check(space.Handled && !Find<Border>(review, "HiddenNotice").IsVisible,
                "Space withdraws the focused entry and removes the final hidden-item warning.");

            var visibleCheckBox = FindVisual<CheckBox>(GetListRow(list, 1)) ?? throw new InvalidOperationException("Missing item checkbox.");
            SetChoice(visibleCheckBox, false);
            Check(!Find<Button>(review, "ConfirmButton").IsEnabled, "Withdrawing all entries prevents confirmation.");
            SetChoice(visibleCheckBox, true);
            Click(Find<Button>(review, "ConfirmButton"));
        });
        Check(accepted == true && review.ConfirmedIds.SequenceEqual(["seen"]), "Only retained checked IDs are returned.");
        Check(!File.Exists(PreferencePath(preferences)), "A one-off choice creates no preference.");
        Console.WriteLine("PASS narrow window, adjacent controls, full paths, filtered-out withdrawal and confirmed IDs");
    }

    private static void StandardWidthDisplay(string preferences, bool capture)
    {
        var syntheticIcon = BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, new byte[16 * 16 * 4], 16 * 4);
        var owner = new Window { Icon = syntheticIcon, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        owner.Show();
        try
        {
            var review = NewReview(preferences);
            review.Owner = owner;
            Check(RunHidden(review, () =>
            {
                var layout = Find<Grid>(review, "ReviewLayout");
                Check(layout.ActualWidth > 720 && review.Title == "复核所选文件", "The standard review uses its revised title and full layout.");
                Check(ReferenceEquals(review.Icon, syntheticIcon), "The review inherits the project window icon.");
                if (capture)
                    Capture(layout, 96, "review-standard.png");

                SetChoice(Find<CheckBox>(review, "IsolateOption"), false);
                layout.UpdateLayout();
                var riskText = Find<TextBlock>(review, "RiskText");
                Check(riskText.IsVisible && riskText.Text.Contains("无法恢复"), "Permanent risks remain visible at the standard width.");
                Check(((SolidColorBrush)Find<Button>(review, "ConfirmButton").Background).Color == Color.FromRgb(185, 67, 50),
                    "The permanent action uses the warning color.");
                if (capture)
                    Capture(layout, 96, "review-standard-permanent.png");

                AnswerSecondPrompt(review, prompt =>
                {
                    Check(ReferenceEquals(prompt.Icon, syntheticIcon), "The second dialog inherits the project window icon.");
                    if (capture)
                        Capture(Find<Border>(prompt, "DeleteLayout"), 96, "review-permanent-confirmation.png");
                    Invoke(Find<Button>(prompt, "CancelDeleteButton"));
                });
                review.Close();
            }) != true, "Cancelling the permanent action leaves the standard review unconfirmed.");
        }
        finally
        {
            owner.Close();
        }
        Console.WriteLine("PASS standard-width isolation and permanent modes, warning color, owner icon and nested icon");
    }

    private static void RememberIsolationAndClear(string preferences)
    {
        var review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            SetChoice(Find<CheckBox>(review, "RememberOption"), true);
            Click(Find<Button>(review, "ConfirmButton"));
        }) == true, "Remembered isolation is accepted.");
        ReadThroughChildProcess(preferences, "isolate");

        review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            SetChoice(Find<CheckBox>(review, "RememberOption"), false);
            Invoke(Find<Button>(review, "CancelButton"));
        }) != true, "Cancelling an opt-out leaves the saved choice in place.");
        ReadThroughChildProcess(preferences, "isolate");

        review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            SetChoice(Find<CheckBox>(review, "RememberOption"), false);
            Click(Find<Button>(review, "ConfirmButton"));
        }) == true, "An accepted opt-out uses the current disposition.");
        Check(!File.Exists(PreferencePath(preferences)), "An accepted opt-out clears the preference.");
        ReadThroughChildProcess(preferences, "default");
        Console.WriteLine("PASS cross-process memory, cancel without persisting, and confirmed opt-out");
    }

    private static void CancelAndAcceptPermanent(string preferences)
    {
        var review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            SetChoice(Find<CheckBox>(review, "IsolateOption"), false);
            SetChoice(Find<CheckBox>(review, "RememberOption"), true);
            Check(Find<Border>(review, "RiskNotice").IsVisible, "Permanent deletion warns immediately.");
            Check((string)Find<Button>(review, "ConfirmButton").Content == "继续永久删除", "The first action describes permanent deletion.");

            AnswerSecondPrompt(review, prompt =>
            {
                var cancel = Find<Button>(prompt, "CancelDeleteButton");
                Check(cancel.IsDefault && cancel.IsCancel, "Cancel is the default and Escape action.");
                Check(ReferenceEquals(FocusManager.GetFocusedElement(prompt), cancel), "Cancel holds the initial focus scope.");
                Check(!Find<Button>(prompt, "DeleteButton").IsDefault, "Permanent deletion has no default action.");
                Invoke(cancel);
            });
            Check(review.ConfirmedIds.Count == 0 && !File.Exists(PreferencePath(preferences)),
                "Declining the second prompt returns no executable selection and saves nothing.");
            review.Close();
        }) != true, "Closing the first window discards the pending change.");

        review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            SetChoice(Find<CheckBox>(review, "IsolateOption"), false);
            SetChoice(Find<CheckBox>(review, "RememberOption"), true);
            AnswerSecondPrompt(review, prompt => Click(Find<Button>(prompt, "DeleteButton")));
        }) == true && !review.UseIsolation && review.RememberChoice, "Explicit second confirmation returns permanent deletion.");
        ReadThroughChildProcess(preferences, "permanent");

        review = NewReview(preferences);
        Check(RunHidden(review, () =>
        {
            Check(!review.UseIsolation && review.RememberChoice, "The saved direct mode opens selected.");
            AnswerSecondPrompt(review, prompt => Invoke(Find<Button>(prompt, "CancelDeleteButton")));
            review.Close();
        }) != true, "A remembered mode still needs separate confirmation on every invocation.");
        Console.WriteLine("PASS immediate warning, explicit second confirmation, safe default focus and repeated prompting");
    }

    private static void PurgeOnlyPreservesChoice(string preferences)
    {
        string before = File.ReadAllText(PreferencePath(preferences));
        var review = NewReview(preferences, purgeOnly: true);
        Check(RunHidden(review, () =>
        {
            Check(!Find<WrapPanel>(review, "ChoiceControls").IsVisible && !review.UseIsolation && !review.RememberChoice,
                "The quarantine purge has no remembered disposition controls.");
            AnswerSecondPrompt(review, prompt =>
            {
                Check((string)Find<Button>(prompt, "DeleteButton").Content == "永久清除", "The purge describes quarantined entries.");
                Click(Find<Button>(prompt, "DeleteButton"));
            });
        }) == true, "The isolated batch can be explicitly confirmed.");
        Check(File.ReadAllText(PreferencePath(preferences)) == before, "Purging leaves the preference file unchanged.");
        Console.WriteLine("PASS isolated purge keeps preference file unchanged");
    }

    private static void CorruptionAndWriteFailure(string preferences)
    {
        string file = PreferencePath(preferences);
        foreach (string malformed in new[]
        {
            "{",
            """{"version":1}""",
            """{"version":2,"disposition":"permanent"}""",
            """{"version":1,"disposition":"isolate","disposition":"permanent"}"""
        })
        {
            File.WriteAllText(file, malformed);
            ReadThroughChildProcess(preferences, "default");
        }

        File.Delete(file);
        Directory.CreateDirectory(file);
        try
        {
            var review = NewReview(preferences);
            Check(RunHidden(review, () =>
            {
                Check(review.UseIsolation && !review.RememberChoice, "Unusable preferences safely default to isolation.");
                SetChoice(Find<CheckBox>(review, "RememberOption"), true);
                Click(Find<Button>(review, "ConfirmButton"));
                Check(Find<TextBlock>(review, "PreferenceError").IsVisible && review.ConfirmedIds.Count == 0,
                    "A failed preference write keeps the confirmation open and visible.");
                review.Close();
            }) != true, "Preference update failure can be cancelled safely.");
            Check(!Directory.EnumerateFiles(preferences, "*.tmp").Any(), "Failed atomic updates remove their temporary file.");
        }
        finally
        {
            Directory.Delete(file);
        }
        Console.WriteLine("PASS corrupt or unsupported settings fall back, and failed writes remain recoverable");
    }

    private static void EmptySelection(string preferences)
    {
        var review = NewReview(preferences, rows: []);
        Check(RunHidden(review, () =>
        {
            Check(Find<TextBlock>(review, "EmptyList").IsVisible && !Find<Button>(review, "ConfirmButton").IsEnabled,
                "Empty input does not produce an executable selection.");
            review.Close();
        }) != true && review.ConfirmedIds.Count == 0, "Empty input returns no IDs.");
        Console.WriteLine("PASS empty review stays non-executable");
    }

    private static ReviewDialog NewReview(string preferences, bool purgeOnly = false, ReviewRow[]? rows = null)
    {
        return new ReviewDialog(rows ?? Rows, preferences, purgeOnly)
        {
            Opacity = 0,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
    }

    private static bool? RunHidden(ReviewDialog review, Action interaction)
    {
        Exception? failure = null;
        var deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        deadline.Tick += (_, _) =>
        {
            failure = new TimeoutException("A hidden modal window did not complete.");
            CloseModalWindows(review);
        };
        review.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                interaction();
            }
            catch (Exception error)
            {
                failure = error;
                CloseModalWindows(review);
            }
        });
        deadline.Start();
        try
        {
            bool? result = review.ShowDialog();
            if (failure is not null)
                throw new InvalidOperationException("Hidden WPF window check failed.", failure);
            return result;
        }
        finally
        {
            deadline.Stop();
        }
    }

    private static void CloseModalWindows(ReviewDialog review)
    {
        foreach (Window owned in review.OwnedWindows.Cast<Window>().ToArray())
            owned.Close();
        if (review.IsVisible)
            review.Close();
    }

    private static void AnswerSecondPrompt(ReviewDialog review, Action<DeleteConfirmationDialog> interaction)
    {
        Exception? failure = null;
        bool visited = false;
        DispatcherOperation operation = review.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var prompt = review.OwnedWindows.OfType<DeleteConfirmationDialog>().SingleOrDefault();
            try
            {
                Check(prompt is { IsVisible: true, Opacity: 0, ShowActivated: false }, "The second WPF dialog is rendered in hidden test mode.");
                visited = true;
                interaction(prompt!);
            }
            catch (Exception error)
            {
                failure = error;
                prompt?.Close();
            }
        });
        Click(Find<Button>(review, "ConfirmButton"));
        operation.Abort();
        if (failure is not null)
            throw new InvalidOperationException("Secondary confirmation check failed.", failure);
        Check(visited, "The first confirmation must open the separate delete dialog.");
    }

    private static void ReadThroughChildProcess(string preferences, string expected)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("Missing dotnet host."))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--read-choice");
        start.ArgumentList.Add(preferences);
        start.ArgumentList.Add(expected);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start preference checker.");
        if (!process.WaitForExit(12000))
        {
            process.Kill();
            throw new TimeoutException("The cross-process preference check timed out.");
        }
        Check(process.ExitCode == 0, process.StandardError.ReadToEnd());
    }

    private static void CheckChoiceFromNewProcess(string preferences, string disposition)
    {
        var review = NewReview(preferences);
        RunHidden(review, () =>
        {
            Check(review.UseIsolation == (disposition != "permanent"), "The new process loaded the expected disposition.");
            Check(review.RememberChoice == (disposition != "default"), "The new process loaded the expected remember state.");
            review.Close();
        });
    }

    private static string PreferencePath(string preferences)
    {
        return Path.Combine(preferences, ReviewPreferenceStore.FileName);
    }

    private static T Find<T>(Window window, string name) where T : FrameworkElement
    {
        return window.FindName(name) as T ?? throw new InvalidOperationException($"Missing control {name}.");
    }

    private static ListBoxItem GetListRow(ListBox list, int index)
    {
        list.ScrollIntoView(list.Items[index]);
        list.UpdateLayout();
        return (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
    }

    private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match)
            return match;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindVisual<T>(VisualTreeHelper.GetChild(root, index)) is T child)
                return child;
        }
        return null;
    }

    private static void SetChoice(CheckBox checkbox, bool value)
    {
        checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, value);
    }

    private static void Click(Button button)
    {
        Check(button.IsEnabled, $"The {button.Name} action is available.");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }

    private static void Invoke(Button button)
    {
        var provider = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        provider.Invoke();
    }

    private static void Capture(FrameworkElement layout, int dpi, string name)
    {
        int width = (int)Math.Ceiling(layout.ActualWidth * dpi / 96);
        int height = (int)Math.Ceiling(layout.ActualHeight * dpi / 96);
        var image = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        image.Render(layout);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name));
        encoder.Save(file);
    }

    private static void Check(bool predicate, string message)
    {
        if (!predicate)
            throw new InvalidOperationException(message);
    }
}
