using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DGRV3TS;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var folder = Directory.CreateTempSubdirectory("v3-winforms-tests-");
        try
        {
            var path = Path.Combine(folder.FullName, "dialogues.txt");
            File.WriteAllLines(path, ["First dialogue", "Second dialogue", "Third dialogue", "Fourth dialogue"]);
            File.WriteAllText(Path.Combine(folder.FullName, "vars_bak.txt"), """
                // Zeta
                VAR_ZETA, Parola breve | comune
                VAR_BETA, Seconda voce | comune
                // Alfa
                VAR_ALFA, Terza voce | comune
                """);

            using var editor = new Operations(path);
            using var context = new ApplicationContext(editor);
            var exitCode = 1;
            editor.Shown += async (_, _) =>
            {
                try
                {
                    CheckVariableOrder(editor);
                    await CheckPreview(editor);
                    await CheckNavigation(editor);
                    exitCode = 0;
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error);
                }
                finally
                {
                    // This editor owns a disposable fixture, including its unsaved text.
                    context.ExitThread();
                }
            };
            Application.Run(context);
            return exitCode;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void CheckVariableOrder(Operations editor)
    {
        var categories = Find<ComboBox>(editor, "_category");
        var variables = Find<ListBox>(editor, "_variables");
        Equal("Tutte le categorie, Zeta, Alfa", string.Join(", ", categories.Items.Cast<string>()), "Category order");
        CheckTokens("VAR_ZETA, VAR_BETA, VAR_ALFA");
        Find<TextBox>(editor, "_variableQuery").Text = "comune";
        CheckTokens("VAR_ZETA, VAR_BETA, VAR_ALFA");
        categories.SelectedIndex = 1;
        CheckTokens("VAR_ZETA, VAR_BETA");
        Console.WriteLine("PASS dictionary file order, search and category filter");

        void CheckTokens(string expected)
        {
            var tokens = variables.Items.Cast<object>().Select(item => item.ToString()!.Split("  →  ", 2)[0]);
            Equal(expected, string.Join(", ", tokens), "Variable order");
        }
    }

    private static async Task CheckPreview(Operations editor)
    {
        Find<Button>(editor, "_previewButton").PerformClick();
        using var preview = editor.OwnedForms.OfType<DialoguePreviewWindow>().Single();
        var picture = preview.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<PreviewImageBox>().Single();
        var openingFrame = picture.Image;
        await WaitFor(() => picture.Image is not null && !ReferenceEquals(picture.Image, openingFrame), "Initial preview render");
        var frame = picture.Image!;
        var originalPixels = Encode(frame);
        var translation = Find<RichTextBox>(editor, "_translation");
        translation.SelectAll();
        translation.SelectedText = @"Testo\nVAR_ZETA";
        await Task.Delay(500);
        if (!ReferenceEquals(frame, picture.Image))
            throw new InvalidOperationException("Text editing rendered a frame before the refresh button was clicked.");

        var refresh = Find<Button>(editor, "_refreshPreviewButton");
        refresh.PerformClick();
        var resolvedPixels = Encode(picture.Image!);
        if (resolvedPixels.SequenceEqual(originalPixels))
            throw new InvalidOperationException("The refresh button did not update the image.");

        translation.Text = "Testo\r\nParola breve";
        refresh.PerformClick();
        if (!resolvedPixels.SequenceEqual(Encode(picture.Image!)))
            throw new InvalidOperationException(@"The token immediately after \n rendered differently from its resolved value.");
        preview.Close();
        Console.WriteLine("PASS editing leaves the preview steady until refresh, with expansion after an escaped newline");

        static byte[] Encode(Image image)
        {
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
    }

    private static async Task CheckNavigation(Operations editor)
    {
        foreach (var summary in editor.OwnedForms.OfType<VerticalView>()) summary.Hide();
        editor.TopMost = true;
        editor.Activate();
        var line = Find<NumericUpDown>(editor, "_line");
        var next = Find<Button>(editor, "_nextButton");
        var previous = Find<Button>(editor, "_previousButton");

        Equal(1m, line.Value, "Starting dialogue");
        await ClickWithMouse(next, 2);
        Equal(2m, line.Value, "Rapid Next clicks");
        await ClickWithMouse(previous, 2);
        Equal(1m, line.Value, "Rapid Previous clicks after changing direction");
        Equal("Testo\nParola breve", Find<RichTextBox>(editor, "_translation").Text.Replace("\r\n", "\n"), "Translation after navigation");

        await ClickWithMouse(next, 1);
        Equal(2m, line.Value, "Single mouse click");
        await Task.Delay(250);
        await ClickWithMouse(next, 1);
        Equal(3m, line.Value, "Another click after the duplicate-click window");
        previous.PerformClick();
        previous.PerformClick();
        Equal(1m, line.Value, "Button activation without mouse input");
        Console.WriteLine("PASS duplicate Next and Previous clicks and non-mouse button activation");
    }

    private static async Task ClickWithMouse(Button button, int count)
    {
        var delivered = 0;
        void Observe(object? sender, EventArgs args)
        {
            if (args is MouseEventArgs { Button: MouseButtons.Left }) delivered++;
        }

        button.Click += Observe;
        try
        {
            const uint leftButtonDown = 0x0201;
            const uint leftButtonUp = 0x0202;
            var position = (nint)((button.ClientSize.Height / 2 << 16) | (button.ClientSize.Width / 2));
            for (var index = 0; index < count; index++)
            {
                if (!PostMessageW(button.Handle, leftButtonDown, 1, position)
                    || !PostMessageW(button.Handle, leftButtonUp, 0, position))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            await WaitFor(() => delivered == count, $"Delivery of {count} mouse clicks to {button.Name}");
        }
        finally
        {
            button.Click -= Observe;
        }
    }

    private static async Task WaitFor(Func<bool> condition, string description)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(5)) throw new TimeoutException(description);
            await Task.Delay(15);
        }
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        (T)parent.Controls.Find(name, searchAllChildren: true).Single();

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{description}: expected [{expected}], actual [{actual}].");
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
