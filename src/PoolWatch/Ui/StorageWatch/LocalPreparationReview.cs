using System.Runtime.InteropServices;
using PoolWatch.Core.Storage.Preparation;
using PoolWatch.Ui.Setup;

namespace PoolWatch.Ui.StorageWatch;

internal sealed partial class LocalPreparationForm
{
    private void Detail(string? page)
    {
        if (page is not null && _detail is null && WindowState == FormWindowState.Normal)
        {
            _beforeDetail = ClientSize;
            ResizeInsideScreen(new(Math.Max(ClientSize.Width, S(1000)), Math.Max(ClientSize.Height, S(680))));
        }
        if (page is null && _beforeDetail is { } prior)
        {
            ResizeInsideScreen(prior);
            _beforeDetail = null;
        }
        _detail = page;
        Sync(true);
    }

    private void Checks(PreparationRun run)
    {
        Title("Check the results");
        Add("These checks use your saved overview. No locations are read again.");
        var checks = AnomalyRules.Check(run);
        if (checks.Findings.Count == 0) Add("The local checks found no inconsistencies.", _fonts.Bold);
        foreach (var check in checks.Findings)
            Add(check switch
            {
                PreparationCheckId.C1 => "A location overlaps another category, or a size exceeds drive capacity.",
                PreparationCheckId.C2 => "An installed tool is missing an expected location.",
                PreparationCheckId.C4 => "A file length was outside the range we can report.",
                PreparationCheckId.C5 => "An incomplete check was labelled complete.",
                _ => "A location could not be read and the reason is missing."
            }, _fonts.Bold);

        if (_reply is not null)
        {
            Add("Reviewer’s opinion", _fonts.Bold);
            Add(string.Join("    ", _reply.Verdicts.Select(v => $"{v.Id}  {v.Verdict}")));
        }
        if (_request is null)
        {
            Add("You can also ask an agent to check the figures. You’ll see the exact request before you copy it. No agent starts automatically.");
            ActionButton("Preview request", () => { _request = VerificationPrompt.Create(run); Sync(true); }, true);
        }
        else
        {
            Add("Copy this request to a trusted agent. Its provider can receive the figures if you paste them there. Keep file access and commands off.");
            var preview = Editor(_request.Text, "Exact request", readOnly: true);
            var reply = Editor("", "Paste the reply here", readOnly: false);
            var status = Line("Paste the reply above, then select Check reply.", _fonts.Small, SetupTheme.Muted);
            _body.Controls.Add(status);
            ActionButton("Check reply", () =>
            {
                var answer = VerificationReply.TryAccept(run, _request, reply.Text);
                if (answer is null)
                {
                    status.Text = "This reply does not match the request. No changes were made.";
                    status.AccessibleName = status.Text;
                    Arrange();
                    return;
                }
                _reply = answer;
                _request = null;
                Sync(true);
            }, true);
            ActionButton("Copy request", () =>
            {
                try { Clipboard.SetText(_request.Text); status.Text = "Copied. Paste the reply into the empty box."; }
                catch (ExternalException) { preview.SelectAll(); status.Text = "The clipboard is busy. Copy the selected text when ready."; }
                status.AccessibleName = status.Text;
                Arrange();
            });
        }
        ActionButton("Back", () => Detail(null));
    }

    private TextBox Editor(string text, string label, bool readOnly)
    {
        var box = new TextBox
        {
            AccessibleName = label, Multiline = true, ReadOnly = readOnly, MaxLength = readOnly ? 65536 : 4096,
            Text = text, WordWrap = true, ScrollBars = ScrollBars.Vertical, Font = _fonts.Small,
            MinimumSize = new(0, S(readOnly ? 145 : 76)), BackColor = SetupTheme.Window, ForeColor = SetupTheme.Ink
        };
        _body.Controls.Add(box);
        return box;
    }

    private void Feedback(PreparationRun run)
    {
        Title("Preview feedback");
        Add("This file contains counts, coverage and check results. It leaves out names, paths and conversation text. Nothing is uploaded.");
        Add("Save a copy for yourself. If you choose to share it with the project on GitHub, it will be public.");
        _feedback = FeedbackBundle.Create(run, _reply);
        if (_feedback is not null)
        {
            Editor(_feedback.Text, "Exact feedback file", readOnly: true);
            var caption = Line("The copy is saved in the app’s local data folder.", _fonts.Small, SetupTheme.Muted);
            _body.Controls.Add(caption);
            if (_save is not null) ActionButton("Save a copy", () =>
            {
                caption.Text = _save(_feedback) is { } file ? $"Saved to {file}" : "The copy could not be saved.";
                caption.AccessibleName = caption.Text;
                Arrange();
            }, true);
        }
        else Add("This overview could not be prepared for sharing.");
        ActionButton("Back", () => Detail(null));
    }
}
