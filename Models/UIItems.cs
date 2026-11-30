using System.ComponentModel;
using WallLift.Services;

namespace WallLift.Models;

public sealed class SizePreset : INotifyPropertyChanged
{
    public SizePreset(string id, string name, int? width, int? height)
    {
        Id = id;
        Name = name;
        Width = width;
        Height = height;
    }

    public string Id { get; }
    public string Name { get; }
    public int? Width { get; }
    public int? Height { get; }
    public bool IsCustom => Width is null || Height is null;
    public string Label => IsCustom ? LocalizationService.T("settings.preset.custom") : Name;

    public override string ToString() => Label;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshLabel() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
}

public sealed class FormatOption : INotifyPropertyChanged
{
    public FormatOption(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string Name { get; }
    public string Label => Id == "keep" ? LocalizationService.T("settings.format.keep") : Name;

    public override string ToString() => Label;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshLabel() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
}
