using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Uix.TestApp.Wpf;

/// <summary>
/// A TextBox whose UIA <c>Name</c> stays empty even with <c>AutomationProperties.LabeledBy</c> (WPF would otherwise copy the
/// label's text into the name). Like many native controls, the label is then reachable only via UIA <c>LabeledBy</c> –
/// the case the S12a key <c>labeledby</c> is for.
/// </summary>
public sealed class LabeledOnlyTextBox : TextBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(LabeledOnlyTextBox owner) : TextBoxAutomationPeer(owner)
    {
        protected override string GetNameCore() => AutomationProperties.GetName(Owner) ?? "";
    }
}
