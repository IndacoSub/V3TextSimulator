using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DGRV3TS;
using DGRV3TS.Core;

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
                    CheckVariableOrder(editor, folder.FullName);
                    await CheckPreview(editor, folder.FullName);
                    await CheckClipboardPaste(editor);
                    await CheckNavigation(editor);
                    await CheckAutomaticReuseOnOpen(folder.FullName, allAutomatic: false);
                    await CheckAutomaticReuseOnOpen(folder.FullName, allAutomatic: true);
                    await CheckAutomaticReuseOnOpen(folder.FullName, allAutomatic: true, replaceOtherFiles: true);
                    await CheckPoLineBreaksOnSave(folder.FullName);
                    await CheckEmptySuggestions(folder.FullName);
                    await CheckPoBatches(folder.FullName);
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

    private static void CheckVariableOrder(Operations editor, string fixture)
    {
        var categories = Find<ComboBox>(editor, "_category");
        var variables = Find<ListBox>(editor, "_variables");
        Equal("Tutte le categorie, Zeta, Alfa", string.Join(", ", categories.Items.Cast<string>()), "Category order");
        CheckTokens("VAR_ZETA, VAR_BETA, VAR_ALFA");
        var query = Find<TextBox>(editor, "_variableQuery");
        query.Text = "comune";
        CheckTokens("VAR_ZETA, VAR_BETA, VAR_ALFA");
        categories.SelectedIndex = 1;
        CheckTokens("VAR_ZETA, VAR_BETA");
        query.Clear();
        File.WriteAllText(Path.Combine(fixture, "vars_bak.txt"), """
            // Orologi
            VAR_PENDULUM, Pendolo
            // Accessori
            VAR_ZETA, Parola breve
            """);
        var reload = editor.MainMenuStrip!.Items.OfType<ToolStripMenuItem>()
            .SelectMany(item => item.DropDownItems.OfType<ToolStripMenuItem>())
            .Single(item => item.Name == "_reloadVariablesItem");
        reload.PerformClick();
        Equal("Tutte le categorie, Orologi, Accessori", string.Join(", ", categories.Items.Cast<string>()), "Category order after reloading");
        CheckTokens("VAR_PENDULUM, VAR_ZETA");
        Console.WriteLine("PASS dictionary file order, search, category filter and reload");

        void CheckTokens(string expected)
        {
            var tokens = variables.Items.Cast<object>().Select(item => item.ToString()!.Split("  →  ", 2)[0]);
            Equal(expected, string.Join(", ", tokens), "Variable order");
        }
    }

    private static async Task CheckPreview(Operations editor, string fixture)
    {
        Find<Button>(editor, "_previewButton").PerformClick();
        using var preview = editor.OwnedForms.OfType<DialoguePreviewWindow>().Single();
        var picture = preview.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<PreviewImageBox>().Single();
        var openingFrame = picture.Image;
        await WaitFor(() => picture.Image is not null && !ReferenceEquals(picture.Image, openingFrame), "Initial preview render");
        var frame = picture.Image!;
        var originalPixels = Encode(frame);
        var refresh = Find<Button>(editor, "_refreshPreviewButton");
        var cleanCaption = refresh.Text;
        var translation = Find<RichTextBox>(editor, "_translation");
        translation.SelectAll();
        translation.SelectedText = @"Testo\nVAR_ZETA";
        await Task.Delay(500);
        if (!ReferenceEquals(frame, picture.Image))
            throw new InvalidOperationException("Text editing rendered a frame before the refresh button was clicked.");
        if (refresh.Text == cleanCaption) throw new InvalidOperationException("Editing did not mark the preview as pending.");

        refresh.PerformClick();
        Equal(cleanCaption, refresh.Text, "Refresh indicator after rendering");
        var resolvedPixels = Encode(picture.Image!);
        if (resolvedPixels.SequenceEqual(originalPixels))
            throw new InvalidOperationException("The refresh button did not update the image.");

        translation.Text = "Testo\r\nParola breve";
        refresh.PerformClick();
        if (!resolvedPixels.SequenceEqual(Encode(picture.Image!)))
            throw new InvalidOperationException(@"The token immediately after \n rendered differently from its resolved value.");

        var renderedFrame = picture.Image;
        var renderedText = translation.Text;
        translation.Text = "Prova temporanea";
        if (refresh.Text == cleanCaption) throw new InvalidOperationException("The temporary edit did not mark the preview as pending.");
        translation.Text = renderedText;
        Equal(cleanCaption, refresh.Text, "Indicator after restoring the displayed text");
        if (!ReferenceEquals(renderedFrame, picture.Image))
            throw new InvalidOperationException("Restoring the displayed text redrew the preview.");

        var live = Find<CheckBox>(editor, "_livePreview");
        Equal(false, live.Checked, "Live preview default");
        translation.Text = "In attesa di aggiornamento";
        live.Checked = true;
        await WaitFor(() => !ReferenceEquals(renderedFrame, picture.Image), "Live preview enabled");
        Equal(cleanCaption, refresh.Text, "Indicator cleared after live render");

        var liveFrame = picture.Image;
        translation.Text = "Modifica mentre l'anteprima è attiva";
        await WaitFor(() => !ReferenceEquals(liveFrame, picture.Image), "Live preview while editing");
        liveFrame = picture.Image;
        translation.Text = renderedText;
        live.Checked = false;
        await Task.Delay(250);
        if (!ReferenceEquals(liveFrame, picture.Image))
            throw new InvalidOperationException("Disabling live preview did not cancel its queued render.");
        refresh.PerformClick();
        Equal(cleanCaption, refresh.Text, "Manual refresh after disabling live preview");

        var assetRoot = Path.Combine(fixture, "preview-assets");
        var background = Path.Combine(assetRoot, "Graphics", "Backgrounds", "DR", "test-background.png");
        var sprite = Path.Combine(assetRoot, "Graphics", "Sprites", "DR", "SampleArchivist", "anim001.png");
        WriteArtwork(background, Color.DarkBlue, new Rectangle(0, 0, 64, 96));
        WriteArtwork(sprite, Color.Orange, new Rectangle(1, 2, 20, 30));
        CheckDecodedImages(sprite);

        preview.SetAssetRoot(assetRoot);
        var controls = preview.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<FlowLayoutPanel>().Single();
        var backgrounds = controls.Controls.OfType<ComboBox>()
            .Single(combo => combo.Items.Cast<object>().Any(item => item.ToString() == "test-background"));
        backgrounds.SelectedIndex = 1;
        preview.SetDialogue("SampleArchivist", "anim001", "", "");
        refresh.PerformClick();
        var artworkFrame = Encode(picture.Image!);
        if (artworkFrame.SequenceEqual(resolvedPixels)) throw new InvalidOperationException("The selected artwork was not drawn.");

        var spriteTime = File.GetLastWriteTimeUtc(sprite);
        WriteArtwork(sprite, Color.Gold, new Rectangle(3, 4, 10, 12));
        File.SetLastWriteTimeUtc(sprite, spriteTime.AddSeconds(3));
        refresh.PerformClick();
        var updatedArtworkFrame = Encode(picture.Image!);
        if (updatedArtworkFrame.SequenceEqual(artworkFrame))
            throw new InvalidOperationException("The preview did not redraw the externally changed sprite.");

        File.Delete(background);
        translation.Text = "Pending edit";
        refresh.PerformClick();
        if (refresh.Text == cleanCaption) throw new InvalidOperationException("A failed render cleared the pending indicator.");
        if (!updatedArtworkFrame.SequenceEqual(Encode(picture.Image!)))
            throw new InvalidOperationException("A failed render replaced the last successful frame.");

        WriteArtwork(background, Color.DarkGreen, new Rectangle(0, 0, 64, 96));
        translation.Text = "Testo\r\nParola breve";
        preview.ReloadAssets();
        Equal(cleanCaption, refresh.Text, "Refresh indicator after reloading");
        if (updatedArtworkFrame.SequenceEqual(Encode(picture.Image!)))
            throw new InvalidOperationException("Reload did not redraw the changed artwork.");
        preview.Close();
        Console.WriteLine("PASS manual refresh indicator, escaped newline and artwork reload");

        static byte[] Encode(Image image)
        {
            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
    }

    private static void CheckDecodedImages(string path)
    {
        using var cache = new PreviewBitmapCache();
        var (original, bounds) = cache.Get(path, measureBounds: true);
        Equal(new SpriteRegion(1, 2, 20, 30), bounds, "Original sprite bounds");
        if (!ReferenceEquals(original, cache.Get(path).Image))
            throw new InvalidOperationException("An unchanged asset was decoded again.");

        var oldTime = File.GetLastWriteTimeUtc(path);
        WriteArtwork(path, Color.Purple, new Rectangle(3, 4, 10, 12));
        File.SetLastWriteTimeUtc(path, oldTime.AddSeconds(3));
        var (changed, changedBounds) = cache.Get(path, measureBounds: true);
        if (ReferenceEquals(original, changed)) throw new InvalidOperationException("An external edit reused the old bitmap.");
        Equal(new SpriteRegion(3, 4, 10, 12), changedBounds, "Updated sprite bounds");

        cache.Clear();
        if (ReferenceEquals(changed, cache.Get(path).Image))
            throw new InvalidOperationException("Clearing the cache reused the old bitmap.");
        Console.WriteLine("PASS bitmap reuse, external edit detection and explicit cache invalidation");
    }

    private static void WriteArtwork(string path, Color color, Rectangle region)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new Bitmap(64, 96, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(color))
            graphics.FillRectangle(brush, region);
        bitmap.Save(path, ImageFormat.Png);
    }

    private static async Task CheckClipboardPaste(Operations editor)
    {
        var translation = Find<RichTextBox>(editor, "_translation");
        var previous = translation.Text;
        var clipboard = Clipboard.GetDataObject();
        try
        {
            Clipboard.SetText("Testo sintetico\r\nSeconda riga\\n\r\n");
            translation.SelectAll();
            const uint paste = 0x0302;
            if (!PostMessageW(translation.Handle, paste, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            await WaitFor(() => translation.Text.Replace("\r\n", "\n") == "Testo sintetico\nSeconda riga",
                "Pasting preserves an internal line break and removes trailing ones");
        }
        finally
        {
            translation.Text = previous;
            if (clipboard is null) Clipboard.Clear();
            else Clipboard.SetDataObject(clipboard, true);
        }
        Console.WriteLine("PASS clipboard paste trims trailing dialogue breaks");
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

    private static async Task CheckAutomaticReuseOnOpen(string fixture, bool allAutomatic, bool replaceOtherFiles = false)
    {
        var caseName = allAutomatic ? "po-reuse-complete" : "po-reuse-reviewed";
        if (replaceOtherFiles) caseName += "-with-source-replacement";
        var folder = Directory.CreateDirectory(Path.Combine(fixture, caseName)).FullName;
        var target = Path.Combine(folder, "working.po");
        var donor = Path.Combine(folder, "glossary-source.po");
        var alternative = Path.Combine(folder, "other-source.po");
        const string reviewed = "Testo approvato";
        const string reused = "<CLT=cltSYSTEM>Vēn indica VAR_CLOCK_TOWER" + TranslationReuse.Marker;
        File.WriteAllText(Path.Combine(folder, "vars_bak.txt"), "Vēn\nVAR_CLOCK_TOWER, Torre dell'orologio");
        File.WriteAllText(target, $"""
            msgctxt "0000 | station | Archivist"
            msgid "<CLT=cltSYSTEM>Where is the clock tower?"
            msgstr ""

            msgctxt "0001 | station | Archivist"
            msgid "The bell is quiet."
            msgstr "{(allAutomatic ? "" : reviewed)}"
            """);
        File.WriteAllText(donor, """
            msgctxt "0010 | plaza | Archivist"
            msgid "<CLT=cltSYSTEM>Where is the clock tower?"
            msgstr "<CLT=cltSYSTEM>Vēn indica VAR_CLOCK_TOWER"

            msgctxt "0011 | plaza | Archivist"
            msgid "The bell is quiet."
            msgstr "Una versione diversa"
            """);
        if (allAutomatic)
        {
            File.AppendAllText(target, "\n\n" + """
                msgctxt "0002 | station | Archivist"
                msgid "<CLT=cltSYSTEM>*beep*"
                msgstr ""

                msgctxt "0003 | station | Archivist"
                msgid "<CLT=cltSYSTEM>Where is the clock tower?"
                msgstr ""
                """);
            File.AppendAllText(donor, "\n\n" + """
                msgctxt "0012 | plaza | Archivist"
                msgid "<CLT=cltSYSTEM>*beep*"
                msgstr "<CLT=cltSYSTEM>*beep*"
                """);
            File.WriteAllText(alternative, """
                msgctxt "0020 | plaza | Archivist"
                msgid "<CLT=cltSYSTEM>Where is the clock tower?"
                msgstr "<CLT=cltSYSTEM>Indica la torre accanto alla piazza"
                """);
        }
        var donorBefore = File.ReadAllBytes(donor);
        var targetBefore = File.ReadAllBytes(target);
        var alternativeBefore = allAutomatic ? File.ReadAllBytes(alternative) : [];

        using var editor = new Operations(target);
        editor.Show();
        if (allAutomatic)
        {
            await WaitFor(() => Application.OpenForms.OfType<SuggestionDialog>().Any(dialog => dialog.Owner == editor),
                "Required conflict choice on opening");
            var dialog = Application.OpenForms.OfType<SuggestionDialog>().Single(dialog => dialog.Owner == editor);
            dialog.Close();
            if (!dialog.Visible || dialog.DialogResult != DialogResult.None)
                throw new InvalidOperationException("The AutoTL conflict dialog accepted a close without a translation choice.");
            var hasCancel = dialog.ControlBox || dialog.CancelButton is not null;
            Find<Button>(dialog, replaceOtherFiles ? "_useForAllAndReplace" : "_useForAll").PerformClick();
            Equal(false, hasCancel, "Required conflict dialog has no cancel control");
        }
        var translation = Find<RichTextBox>(editor, "_translation");
        var save = Find<Button>(editor, "_saveButton");
        await WaitFor(() => save.Enabled && translation.Text == reused, "Automatic PO reuse on opening");
        var status = Find<StatusStrip>(editor, "_statusStrip").Items["_status"]!;
        var expectedStatus = allAutomatic
            ? "AutoTL ha completato tutte le battute. Rileggile prima di salvare."
            : "Memoria automatica: 1 battute riutilizzate; 0 avvisi di lettura.";
        if (replaceOtherFiles) expectedStatus += " PO della memoria uniformati 1.";
        Equal(expectedStatus, status.Text, "AutoTL completion status");
        if (!File.ReadAllBytes(target).SequenceEqual(targetBefore))
            throw new InvalidOperationException("Opening the editor overwrote the PO before Save.");

        Find<Button>(editor, "_nextButton").PerformClick();
        var secondTranslation = allAutomatic ? "Una versione diversa" + TranslationReuse.Marker : reviewed;
        Equal(secondTranslation, translation.Text, "Second translation after automatic reuse");
        save.PerformClick();
        var saved = TranslationDocument.Load(target).Entries;
        Equal(reused, saved[0].Translation, "Reused token in the saved PO");
        Equal(secondTranslation, saved[1].Translation, "Second translation in the saved PO");
        if (allAutomatic)
        {
            Equal("<CLT=cltSYSTEM>*beep*" + TranslationReuse.Marker, saved[2].Translation, "Explicit identical PO translation");
            Equal(reused, saved[3].Translation, "The same choice resolves later occurrences on opening");
            if (replaceOtherFiles)
            {
                Equal(reused, TranslationDocument.Load(alternative).Entries.Single().Translation, "The explicit action rewrites the other PO");
                Equal(true, alternativeBefore.SequenceEqual(File.ReadAllBytes(alternative + ".bak")), "The rewritten donor retains its backup");
                var memory = TranslationMemory.Scan(folder, target);
                Equal(1, TranslationReuse.FindSuggestions(memory, saved[0], 0, []).Count, "The normalized sources agree on the next scan");
            }
            else Equal(true, alternativeBefore.SequenceEqual(File.ReadAllBytes(alternative)), "The regular all-occurrences action leaves the competing PO intact");
        }
        if (!File.ReadAllBytes(donor).SequenceEqual(donorBefore))
            throw new InvalidOperationException("Automatic reuse modified the donor PO.");
        Console.WriteLine(replaceOtherFiles ? "PASS opening AutoTL can explicitly rewrite competing donor POs"
            : allAutomatic ? "PASS completed AutoTL invites the user to review before saving"
                : "PASS opening a PO reuses a glossary token and preserves reviewed translations on save");
    }

    private static async Task CheckPoLineBreaksOnSave(string fixture)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "po-line-breaks")).FullName;
        var path = Path.Combine(folder, "working.po");
        File.WriteAllText(path, "msgid \"Open the window.\"\nmsgstr \"\"\n\"Apri\\n\"\n\"la finestra.\"\n");
        using var editor = new Operations(path);
        editor.Show();
        var translation = Find<RichTextBox>(editor, "_translation");
        var save = Find<Button>(editor, "_saveButton");
        await WaitFor(() => translation.Text.Replace("\r\n", "\n") == "Apri\nla finestra.", "Import of multiline PO translation");
        save.PerformClick();
        CheckFiles(@"Apri\n", "imported");

        foreach (var (firstLine, escaped, description) in new[]
        {
            ("Apri", @"Apri\n", "editor-line-break"),
            ("Apri\\", @"Apri\\\n", "editor-literal-backslash")
        })
        {
            // Edit the native control without relying on keyboard focus in the runner.
            translation.SelectAll();
            translation.SelectedText = firstLine + "\r\nla finestra.";
            var expected = firstLine + "\nla finestra.";
            Equal(expected, translation.Text.Replace("\r\n", "\n"), $"{description} text in the editor");
            Equal(expected, TranslationTools.PreviewText(translation.Text), $"{description} preview input");
            save.PerformClick();
            CheckFiles(escaped, description);
        }
        Console.WriteLine("PASS imported and edited line breaks save to PO and TXT with the expected slash count");

        void CheckFiles(string escaped, string description)
        {
            var lines = File.ReadAllLines(path).TakeLast(3).ToArray();
            Equal("msgstr \"\"", lines[0], $"{description} PO field");
            Equal($"\"{escaped}\"", lines[1], $"{description} escaped PO line");
            Equal("\"la finestra.\"", lines[2], $"{description} PO continuation");
            var txt = Path.Combine(folder, description + ".txt");
            TranslationDocument.Load(path).Save(txt);
            Equal(escaped + "la finestra.", File.ReadAllLines(txt)[1], $"{description} TXT dialogue");
        }
    }

    private static async Task CheckEmptySuggestions(string fixture)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "missing-suggestions")).FullName;
        var target = Path.Combine(folder, "working.po");
        File.WriteAllText(target, """
            msgctxt "0000 | workshop | Guide"
            msgid "<CLT=cltMIND>..."
            msgstr ""

            msgctxt "0001 | workshop | Guide"
            msgid "Open the cabinet."
            msgstr ""
            """);
        var rows = Enumerable.Range(0, 10).Select(index => $"""
            msgctxt "{index:0000} | donor | Archivist"
            msgid "<CLT=cltMIND>..."
            msgstr ""
            """);
        var source = string.Join("\n\n", rows);
        File.WriteAllText(Path.Combine(folder, "one.po"), source);
        File.WriteAllText(Path.Combine(folder, "two.po"), source);

        using var editor = new Operations(target);
        editor.Show();
        var save = Find<Button>(editor, "_saveButton");
        var status = Find<StatusStrip>(editor, "_statusStrip").Items["_status"]!;
        await WaitFor(() => save.Enabled && status.Text?.StartsWith("Memoria automatica:", StringComparison.Ordinal) == true,
            "Indexing untranslated PO occurrences");
        var suggest = editor.MainMenuStrip!.Items.OfType<ToolStripMenuItem>()
            .SelectMany(item => item.DropDownItems.OfType<ToolStripMenuItem>())
            .Single(item => item.Name == "_suggestItem");

        await CheckMessage("L'originale compare 20 volte nei file consultati. Tutte le occorrenze sono ancora da tradurre.");
        Find<Button>(editor, "_nextButton").PerformClick();
        await CheckMessage("Nessun suggerimento disponibile per questa battuta.");
        Console.WriteLine("PASS the Suggestions menu reports untranslated occurrences and missing suggestions in a dialog");

        async Task CheckMessage(string expected)
        {
            var observed = CloseMessageBox(editor, "Suggerimenti per questa battuta", expected);
            suggest.PerformClick();
            await observed;
        }
    }

    private static async Task CheckPoBatches(string fixture)
    {
        var root = Path.Combine(fixture, "po-batch");
        var folder = Directory.CreateDirectory(Path.Combine(root, "DGRV3PO", "chapter2")).FullName;
        var txtRoot = Directory.CreateDirectory(Path.Combine(root, "DGRV3")).FullName;
        var opened = Path.Combine(folder, "working.po");
        var second = Path.Combine(folder, "second.po");
        var third = Path.Combine(folder, "third.po");
        var donor = Path.Combine(folder, "donor.po");
        File.WriteAllText(opened, """
            msgid "<CLT=cltMIND>Inspect the lantern."
            msgstr ""

            msgid "<CLT=cltSYSTEM>Check the dial."
            msgstr ""

            msgid "<CLT=cltSYSTEM>"
            msgstr ""
            """);
        File.WriteAllText(second, """
            msgid "Where is the map?"
            msgstr ""

            msgctxt "0001 | workshop"
            msgid "The door is open."
            msgstr ""

            msgctxt "0002 | workshop"
            msgid "The door is open."
            msgstr ""

            msgid "Keep the lantern."
            msgstr "Tieni la lanterna."

            msgctxt "0004 | workshop"
            msgid "Which switch?"
            msgstr ""

            msgctxt "0005 | workshop"
            msgid "Which switch?"
            msgstr ""

            msgctxt "0006 | workshop | Archivist"
            msgid "The door is open."
            msgstr "L'uscio è aperto."
            """);
        File.WriteAllText(third, """
            msgid "Where is the map?"
            msgstr ""

            msgctxt "0001 | workshop | Guide"
            msgid "The door is open."
            msgstr ""

            msgctxt "0002 | workshop | Guide"
            msgid "The door is open."
            msgstr "La porta è aperta."
            """);
        File.WriteAllText(donor, """
            msgid "Where is the map?"
            msgstr "Dov'è la mappa?"

            msgctxt "0001 | workshop | Guide"
            msgid "The door is open."
            msgstr "La porta è aperta."

            msgid "Which switch?"
            msgstr "Quale interruttore?"

            msgid "<CLT=cltSYSTEM>"
            msgstr "<CLT=cltSYSTEM>Solo un esempio."
            """);
        var secondBefore = File.ReadAllBytes(second);
        var thirdBefore = File.ReadAllBytes(third);
        var donorBefore = File.ReadAllBytes(donor);

        using var editor = new Operations(opened);
        editor.Show();
        var save = Find<Button>(editor, "_saveButton");
        var edit = Find<RichTextBox>(editor, "_translation");
        await WaitFor(() => save.Enabled && edit.Text == "<CLT=cltMIND>", "Draft prefill on opening the PO");
        var status = Find<StatusStrip>(editor, "_statusStrip");
        Equal("0/3 tradotti", status.Items["_progress"]!.Text, "The two prefix drafts and the bare control are untranslated");

        var mirror = editor.MainMenuStrip!.Items.OfType<ToolStripMenuItem>()
            .SelectMany(item => item.DropDownItems.OfType<ToolStripMenuItem>())
            .Single(item => item.Name == "_mirrorTxtItem");
        mirror.PerformClick();
        Equal(true, mirror.Checked, "Mirror option can be enabled from the File menu");
        save.PerformClick();
        var written = TranslationDocument.Load(opened).Entries;
        Equal("<CLT=cltMIND>", written[0].Translation, "Saved mind prefix");
        Equal("<CLT=cltSYSTEM>", written[1].Translation, "Saved system prefix");
        Equal("", written[2].Translation, "Standalone tag is not filled by AutoTL");
        var liveTxt = Path.Combine(txtRoot, "chapter2", "working.txt");
        Equal(written[0].Original, TranslationDocument.Load(liveTxt).Entries[0].Original, "Mirrored TXT retains the original until the draft is translated");
        var savedOpenBytes = File.ReadAllBytes(opened);

        var chosenDonor = Path.Combine(folder, "new-donor.po");
        File.WriteAllText(chosenDonor, """
            msgid "<CLT=cltMIND>Inspect the lantern."
            msgstr "<CLT=cltMIND>Esamina la lanterna."

            msgctxt "0001 | workshop | Archivist"
            msgid "The door is open."
            msgstr "Il portone è aperto."

            msgid "Which switch?"
            msgstr "Quale leva?"
            """);
        var chosenBefore = File.ReadAllBytes(chosenDonor);
        Equal(true, Find<Button>(editor, "_translatePoFilesButton").Enabled, "Batch AutoTL button");
        var report = CloseMessageBox(editor, "AutoTL su più PO");
        var resolve = ResolveBatchConflicts();
        await Task.WhenAll(editor.TranslatePoFilesAsync([opened, third, second]), resolve, report);
        const string expected = "Dov'è la mappa?" + TranslationReuse.Marker;
        const string repeated = "Il portone è aperto." + TranslationReuse.Marker;
        written = TranslationDocument.Load(second).Entries;
        Equal(expected, written[0].Translation, "Batch AutoTL applied a unique compatible candidate");
        Equal(repeated, written[1].Translation, "Batch AutoTL used the explicit choice");
        Equal(repeated, written[2].Translation, "The shared choice resolved the next conflict without another dialog");
        Equal("Tieni la lanterna.", written[3].Translation, "Batch AutoTL retained reviewed work");
        Equal("Quale leva?" + TranslationReuse.Marker, written[4].Translation, "A choice for one occurrence was used");
        Equal("Quale interruttore?" + TranslationReuse.Marker, written[5].Translation, "A single-occurrence choice did not override the next choice");
        Equal(repeated, written[6].Translation, "Explicit replacement extends to populated versions indexed in a selected PO");
        var thirdRows = TranslationDocument.Load(third).Entries;
        Equal(expected, thirdRows[0].Translation, "Batch AutoTL processed the second closed PO");
        Equal(repeated, thirdRows[1].Translation, "The later shared choice also updated an earlier eligible occurrence");
        Equal(repeated, thirdRows[2].Translation, "The selected PO also gets its previously populated variant replaced");
        Equal(true, secondBefore.SequenceEqual(File.ReadAllBytes(second + ".bak")), "Batch PO backup");
        Equal(true, thirdBefore.SequenceEqual(File.ReadAllBytes(third + ".bak")), "Selected PO gets one save and keeps its original backup");
        Equal(repeated, TranslationDocument.Load(Path.Combine(txtRoot, "chapter2", "third.txt")).Entries[1].Original,
            "The same batch mirrored the saved PO");
        var donorRows = TranslationDocument.Load(donor).Entries;
        Equal(repeated, donorRows[1].Translation, "The competing PO outside the selection is rewritten on disk");
        Equal("Quale interruttore?", donorRows[2].Translation, "A single-occurrence choice did not rewrite the other PO");
        Equal(true, donorBefore.SequenceEqual(File.ReadAllBytes(donor + ".bak")), "The unselected PO has a backup");
        Equal(true, chosenBefore.SequenceEqual(File.ReadAllBytes(chosenDonor)), "Existing copies of the chosen version are left intact");
        Equal(repeated, TranslationDocument.Load(Path.Combine(txtRoot, "chapter2", "donor.txt")).Entries[1].Original,
            "The rewritten PO outside the selection also gets mirrored");
        Equal("<CLT=cltMIND>Esamina la lanterna." + TranslationReuse.Marker, edit.Text, "Batch refreshed the open draft");
        Equal(true, savedOpenBytes.SequenceEqual(File.ReadAllBytes(opened)), "The already open PO stayed in the editor until Save");
        save.PerformClick();
        Equal(edit.Text, TranslationDocument.Load(liveTxt).Entries[0].Original, "Saving again exports the translation to the same TXT");

        var output = Directory.CreateDirectory(Path.Combine(root, "converted")).FullName;
        var broken = Path.Combine(folder, "broken.po");
        File.WriteAllText(broken, "Unreadable fixture");
        var firstBefore = File.ReadAllBytes(opened);
        Equal(true, Find<Button>(editor, "_convertPoFilesButton").Enabled, "Batch conversion button");
        report = CloseMessageBox(editor, "Converti PO in TXT");
        await editor.ConvertPoFilesAsync([second, broken, opened], output);
        await report;
        Equal(expected, TranslationDocument.Load(Path.Combine(output, "second.txt")).Entries[0].Original, "Batch TXT conversion");
        Equal(false, File.Exists(Path.Combine(output, "broken.txt")), "A malformed PO does not produce a TXT");
        Equal(true, File.ReadAllBytes(liveTxt).SequenceEqual(File.ReadAllBytes(Path.Combine(output, "working.txt"))), "Conversion continues after a bad PO and matches the mirrored TXT byte for byte");
        Equal(true, firstBefore.SequenceEqual(File.ReadAllBytes(opened)), "Batch conversion leaves the PO untouched");
        Console.WriteLine("PASS opening prefixes, bulk AutoTL, mirrored saves and bulk PO-to-TXT conversion");

        async Task ResolveBatchConflicts()
        {
            await ChooseConflict("The door is open.", "Il portone è aperto.", replaceOtherFiles: true);
            await ChooseConflict("Which switch?", "Quale leva?");
            await ChooseConflict("Which switch?", "Quale interruttore?");
        }

        async Task ChooseConflict(string original, string candidate, bool replaceOtherFiles = false)
        {
            SuggestionDialog? dialog = null;
            await WaitFor(() => (dialog = Application.OpenForms.OfType<SuggestionDialog>()
                .FirstOrDefault(form => form.Owner == editor && form.Visible && form.DialogResult == DialogResult.None)) is not null,
                "A decision for the batch conflict " + original);
            var popup = dialog!;
            var panel = popup.Controls.OfType<TableLayoutPanel>().Single();
            var list = panel.Controls.OfType<ListBox>().Single();
            try
            {
                Equal(true, popup.Text.Contains("second.po", StringComparison.Ordinal), "The conflict identifies the target file");
                Equal(true, panel.Controls.OfType<RichTextBox>().Any(box => box.Text == original), "The conflict shows the original");
                popup.Close();
                Equal(true, popup.Visible, "Batch conflict requires a choice");
                list.SelectedIndex = Enumerable.Range(0, list.Items.Count)
                    .Single(index => list.Items[index]!.ToString()!.EndsWith(candidate, StringComparison.Ordinal));
            }
            finally
            {
                var button = replaceOtherFiles ? Find<Button>(popup, "_useForAllAndReplace") : popup.AcceptButton!;
                button.PerformClick();
            }
        }
    }

    private static async Task CloseMessageBox(Operations editor, string title, string? expected = null)
    {
        nint dialog = 0;
        await WaitFor(() =>
        {
            const uint owner = 4;
            while ((dialog = FindWindowExW(0, dialog, "#32770", title)) != 0)
                if (GetWindow(dialog, owner) == editor.Handle) return true;
            return false;
        }, title);
        try
        {
            if (expected is not null && FindWindowExW(dialog, 0, "Static", expected) == 0)
                throw new InvalidOperationException($"Missing message [{expected}].");
        }
        finally
        {
            const uint close = 0x0010;
            if (!PostMessageW(dialog, close, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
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

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint previous, string className, string? windowName);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);
}
