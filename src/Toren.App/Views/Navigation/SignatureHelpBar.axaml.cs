using Avalonia.Controls;
using Toren.Language.CSharp.Models;

namespace Toren.App.Views.Navigation;

/// <summary>Shows the signature of the call being typed, with the current parameter in bold.</summary>
internal sealed partial class SignatureHelpBar : UserControl
{
    public SignatureHelpBar()
    {
        InitializeComponent();
    }

    public void Show(CSharpSignatureHelp help)
    {
        ArgumentNullException.ThrowIfNull(help);
        if (help.Signatures.Count == 0)
        {
            Hide();
            return;
        }

        var signature = help.Signatures[Math.Clamp(help.ActiveSignature, 0, help.Signatures.Count - 1)];
        var label = signature.Label;

        // The parameter text appears inside the parentheses of the label; bold it.
        var activeIndex = Math.Min(help.ActiveParameter, signature.Parameters.Count - 1);
        var start = -1;
        var length = 0;
        var open = label.IndexOf('(');
        if (activeIndex >= 0 && open >= 0)
        {
            var parameter = signature.Parameters[activeIndex];
            start = label.IndexOf(parameter, open + 1, StringComparison.Ordinal);
            length = parameter.Length;
        }

        if (start < 0)
        {
            BeforeRun.Text = label;
            ActiveRun.Text = string.Empty;
            AfterRun.Text = string.Empty;
        }
        else
        {
            BeforeRun.Text = label[..start];
            ActiveRun.Text = label.Substring(start, length);
            AfterRun.Text = label[(start + length)..];
        }

        OverloadText.IsVisible = help.Signatures.Count > 1;
        OverloadText.Text = $"{Math.Clamp(help.ActiveSignature, 0, help.Signatures.Count - 1) + 1} of {help.Signatures.Count} overloads";
        IsVisible = true;
    }

    public void Hide()
    {
        IsVisible = false;
    }
}
