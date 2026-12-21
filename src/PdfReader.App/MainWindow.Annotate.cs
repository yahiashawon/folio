using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PdfReader.App.Controls;
using PdfReader.App.Models;
using PdfReader.App.Services;
using PdfReader.Core.Pdf;
using SymbolIcon = Wpf.Ui.Controls.SymbolIcon;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;

namespace PdfReader.App;

public partial class MainWindow
{
    // ------------------------------------------------------------------ typewriter text

    private async Task CreateFreeTextAsync(int page, PdfRect rect)
    {
        var s = _active;
        if (s is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding text", ToastKind.Warning);
            return;
        }
        var result = await ShowOverlayAsync<Dialogs.FreeTextResult?>(Dialogs.BuildFreeText(
            "Add typewriter text", "", isNew: true, DocView.FreeTextColor, DocView.FreeTextSize,
            $"The text sits inside the box you drew on page {page + 1}. Press Ctrl+Enter to add it.",
            r => CloseOverlay(r)));
        if (result is null) return;
        try
        {
            await s.AddFreeTextAsync(page, rect, result.Color, DocView.FreeTextSize, result.Text);
            DocView.FreeTextColor = result.Color;
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Text added");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't add text", FriendlyError(ex)); }
    }

    private async Task EditFreeTextAsync(int page, int index)
    {
        var s = _active;
        if (s is null) return;
        AnnotationInfo? info;
        try
        {
            var list = await s.GetAnnotationsAsync(page);
            info = list.FirstOrDefault(a => a.Index == index && a.Subtype == 3 && !a.IsStamp);
        }
        catch (Exception ex)
        {
            ShowToast(FriendlyError(ex), ToastKind.Warning);
            return;
        }
        if (info is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow editing text", ToastKind.Warning);
            return;
        }
        var current = new AnnotationColor(info.R, info.G, info.B);
        var result = await ShowOverlayAsync<Dialogs.FreeTextResult?>(Dialogs.BuildFreeText(
            "Edit typewriter text", info.Contents ?? "", isNew: false, current, DocView.FreeTextSize,
            $"Added by {(string.IsNullOrWhiteSpace(info.Author) ? "the document's author" : info.Author)}. Change the wording, the colour, or both.",
            r => CloseOverlay(r)));
        if (result is null) return;
        try
        {
            await s.UpdateAnnotationAsync(page, index, result.Color, result.Text);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Text updated");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't update text", FriendlyError(ex)); }
    }

    // ------------------------------------------------------------------ stamps

    private async Task CreateStampAsync(int page, PdfRect rect)
    {
        var s = _active;
        if (s is null) return;
        if (!s.CanAnnotate)
        {
            ShowToast("This document's security settings do not allow adding stamps", ToastKind.Warning);
            return;
        }
        string name = string.IsNullOrWhiteSpace(DocView.StampName) ? "Approved" : DocView.StampName;
        try
        {
            await s.AddStampAsync(page, rect, name);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast($"Stamp added: {name}");
        }
        catch (Exception ex) { await ShowAlertAsync("Couldn't add stamp", FriendlyError(ex)); }
    }

    // ------------------------------------------------------------------ annotation context menu & recolouring

    private ContextMenu? BuildAnnotationMenu(int page, int index)
    {
        var s = _active;
        if (s is null || !s.TryGetAnnotations(page, out var list)) return null;
        var info = list.FirstOrDefault(a => a.Index == index);
        if (info is null) return null;

        var menu = new ContextMenu { Style = (Style)FindResource("FlyoutMenu") };
        menu.Resources.Add(typeof(MenuItem), new Style(typeof(MenuItem), (Style)FindResource("FlyoutMenuItem")));

        bool editableText = !info.IsStamp && !info.IsSignature && !info.IsReply && info.Subtype is 1 or 3;
        if (editableText)
        {
            var edit = new MenuItem
            {
                Header = info.Subtype == 3 ? "Edit text…" : "Edit note…",
                Icon = new SymbolIcon { Symbol = SymbolRegular.DocumentEdit20, FontSize = 16 },
                IsEnabled = s.CanAnnotate,
            };
            edit.Click += (_, _) =>
            {
                if (info.Subtype == 3) _ = EditFreeTextAsync(page, index);
                else _ = EditNoteAsync(page, index);
            };
            menu.Items.Add(edit);
        }

        bool isComment = !info.IsStamp && !info.IsSignature;
        if (isComment)
        {
            var reply = new MenuItem
            {
                Header = "Reply…",
                Icon = new SymbolIcon { Symbol = SymbolRegular.ArrowReply20, FontSize = 16 },
                IsEnabled = s.CanAnnotate,
            };
            reply.Click += (_, _) => _ = ReplyToAnnotationAsync(page, index);
            menu.Items.Add(reply);

            var status = new MenuItem
            {
                Header = info.HasState ? $"Status: {info.ReviewState}" : "Set status",
                Icon = new SymbolIcon { Symbol = SymbolRegular.Status20, FontSize = 16 },
                IsEnabled = s.CanAnnotate,
            };
            foreach (var state in PdfEngine.ReviewStates)
            {
                string value = state;
                bool current = string.Equals(info.ReviewState, value, StringComparison.OrdinalIgnoreCase);
                string label = value == "None" ? "No status" : value;
                var item = new MenuItem
                {
                    Header = current ? "✓ " + label : label,
                    IsChecked = current,
                    IsEnabled = !current || value == "None",
                };
                item.Click += (_, _) => _ = ChangeAnnotationStatusAsync(page, index, value);
                status.Items.Add(item);
            }
            menu.Items.Add(status);
        }

        if (!info.IsStamp && !info.IsReply && info.Subtype is 1 or 3 or 9 or 10 or 11 or 12 or 15)
        {
            var swatches = info.Subtype == 3 ? Swatch.TextSwatches : Swatch.RecolorSwatches;
            var colour = new MenuItem
            {
                Header = "Colour",
                Icon = new SymbolIcon { Symbol = SymbolRegular.Options20, FontSize = 16 },
                IsEnabled = s.CanAnnotate,
            };
            foreach (var sw in swatches)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 13,
                    Height = 13,
                    Fill = sw.Brush,
                    Stroke = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)),
                    StrokeThickness = 1,
                };
                var item = new MenuItem { Header = sw.Name, Icon = dot };
                var picked = sw.Color;
                item.Click += (_, _) => _ = RecolorAnnotationAsync(page, index, picked);
                colour.Items.Add(item);
            }
            menu.Items.Add(colour);
        }

        menu.Items.Add(new Separator());
        int replyCount = info.IsReply ? 0 : CountThreadReplies(list, info);
        string deleteHeader = info.IsStamp ? "Delete stamp"
            : info.IsReply ? "Delete reply"
            : replyCount > 0 ? (replyCount == 1 ? "Delete thread (1 reply)" : $"Delete thread ({replyCount} replies)")
            : "Delete annotation";
        var delete = new MenuItem
        {
            Header = deleteHeader,
            Icon = new SymbolIcon { Symbol = SymbolRegular.Delete20, FontSize = 16 },
            IsEnabled = s.CanAnnotate,
        };
        delete.Click += (_, _) => _ = DeleteAnnotationAsync(page, index);
        menu.Items.Add(delete);
        return menu;
    }

    private static int CountThreadReplies(IReadOnlyList<AnnotationInfo> list, AnnotationInfo root)
    {
        if (string.IsNullOrEmpty(root.Ref)) return 0;
        var threadRefs = new HashSet<string>(StringComparer.Ordinal) { root.Ref };
        var seen = new HashSet<int>();
        int count = 0;
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var a in list)
            {
                if (!a.IsReply || string.IsNullOrEmpty(a.ParentRef) || !threadRefs.Contains(a.ParentRef)) continue;
                if (!seen.Add(a.Index)) continue;
                count++;
                if (!string.IsNullOrEmpty(a.Ref) && threadRefs.Add(a.Ref)) grew = true;
            }
        }
        return count;
    }

    private async Task RecolorAnnotationAsync(int page, int index, AnnotationColor color)
    {
        var s = _active;
        if (s is null) return;
        try
        {
            await s.UpdateAnnotationAsync(page, index, color, null);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Colour updated");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    private async Task DeleteAnnotationAsync(int page, int index)
    {
        var s = _active;
        if (s is null) return;
        try
        {
            await s.RemoveAnnotationAsync(page, index);
            UpdateTitleUi();
            UpdateStatusBar();
            ShowToast("Annotation deleted");
        }
        catch (Exception ex) { ShowToast(FriendlyError(ex), ToastKind.Warning); }
    }

    // ------------------------------------------------------------------ form filling

    private async Task HandleFormFieldAsync(int page, int index, FormFieldInfo field)
    {
        var s = _active;
        if (s is null) return;
        if (!s.Info.CanFillForms)
        {
            ShowToast("This document's security settings do not allow filling forms", ToastKind.Warning);
            return;
        }
        if (field.IsReadOnly)
        {
            ShowToast("This form field is read-only", ToastKind.Warning);
            return;
        }
        try
        {
            if (field.FieldType == FormFieldType.Signature)
            {
                await FillSignatureFieldAsync(s, page, index, field);
                return;
            }
            if (field.IsButton || field.FieldType == FormFieldType.PushButton)
            {
                await s.ClickFormFieldAsync(page, index);
                UpdateTitleUi();
                UpdateStatusBar();
                ShowToast(field.FieldType == FormFieldType.PushButton ? "Button pressed" : "Form field updated");
                return;
            }
            if (field.IsChoice)
            {
                var options = field.Options.Select(o => o.Label).ToList();
                var selected = new HashSet<int>();
                for (int i = 0; i < field.Options.Count; i++)
                    if (field.Options[i].Selected) selected.Add(i);
                var picked = await ShowOverlayAsync<int[]?>(Dialogs.BuildFormChoice(
                    field.DisplayName, options, selected, field.IsMultiSelect, r => CloseOverlay(r)));
                if (picked is null || picked.Length == 0) return;
                foreach (int position in picked)
                {
                    if (position < 0 || position >= field.Options.Count) continue;
                    await s.SelectFormOptionAsync(page, index, field.Options[position].Index);
                }
                UpdateTitleUi();
                UpdateStatusBar();
                ShowToast("Form field updated");
                return;
            }
            if (field.FieldType is FormFieldType.TextField or FormFieldType.ComboBox)
            {
                string? text = await ShowOverlayAsync<string?>(Dialogs.BuildFormText(
                    field.DisplayName, field.Value ?? "", field.IsMultiline, field.IsPassword, r => CloseOverlay(r)));
                if (text is null) return;
                await s.SetFormTextAsync(page, index, text);
                UpdateTitleUi();
                UpdateStatusBar();
                ShowToast("Form field updated");
                return;
            }
            ShowToast("This form field type isn't supported", ToastKind.Warning);
        }
        catch (Exception ex)
        {
            ShowToast(FriendlyError(ex), ToastKind.Warning);
        }
    }
}
