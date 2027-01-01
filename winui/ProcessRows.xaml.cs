using Microsoft.UI.Xaml;

namespace RustyPreview;

public sealed partial class ProcessRows : ResourceDictionary
{
    public ProcessRows() => InitializeComponent();
}

public sealed record ProcessLine(string Name, string Pid)
{
    public string Description => $"{Name} · PID {Pid}";
    public override string ToString() => Description;
}
