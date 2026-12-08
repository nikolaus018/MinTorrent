using System.ComponentModel;
using System.Runtime.CompilerServices;
using MinTorrent.Helpers;

namespace MinTorrent.Models;

public class TorrentFileItem : INotifyPropertyChanged
{
    private double _progress;
    private string _formattedProgress = "0%";
    private bool _isIncluded = true;

    public MonoTorrent.ITorrentManagerFile? File { get; set; }

    /// <summary>False when the user unticked the file, so it isn't downloaded.</summary>
    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (_isIncluded != value)
            {
                _isIncluded = value;
                OnPropertyChanged();
            }
        }
    }

    public string Path { get; set; } = string.Empty;
    public long Length { get; set; }
    public string FormattedLength => FormatHelper.FormatBytes(Length);

    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) > 0.01)
            {
                _progress = value;
                OnPropertyChanged();
                FormattedProgress = $"{_progress:F1}%";
            }
        }
    }

    public string FormattedProgress
    {
        get => _formattedProgress;
        private set
        {
            if (_formattedProgress != value)
            {
                _formattedProgress = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
