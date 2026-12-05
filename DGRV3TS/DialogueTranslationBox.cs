using System.Runtime.InteropServices;
using DGRV3TS.Core;

namespace DGRV3TS;

internal sealed class DialogueTranslationBox : RichTextBox
{
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && (e.KeyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert)) && PasteDialogueText())
            e.SuppressKeyPress = true;
    }

    protected override void WndProc(ref Message message)
    {
        const int paste = 0x0302;
        if (message.Msg != paste || !PasteDialogueText()) base.WndProc(ref message);
    }

    private bool PasteDialogueText()
    {
        if (ReadOnly) return false;
        try
        {
            if (!Clipboard.ContainsText()) return false;
            var text = TranslationTools.TrimTrailingLineBreaks(Clipboard.GetText());
            if (text.Length != 0) SelectedText = text;
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}
