using System.ComponentModel;
using Estudio.Setup.Core;

namespace Estudio.Setup.Windows;

public sealed class InstallerModeOption : INotifyPropertyChanged
{
    private bool _isSelected;

    public InstallerModeOption(SetupMode mode, string title, string description, string actionText, bool isDanger = false)
    {
        Mode = mode;
        Title = title;
        Description = description;
        ActionText = actionText;
        IsDanger = isDanger;
    }

    public SetupMode Mode { get; }
    public string Title { get; }
    public string Description { get; }
    public string ActionText { get; }
    public bool IsDanger { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
