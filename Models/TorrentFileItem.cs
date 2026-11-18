using System.ComponentModel;
using System.Runtime.CompilerServices;
using MinTorrent.Helpers;

namespace MinTorrent.Models;

public class TorrentFileItem : INotifyPropertyChanged
{
    private double _progress;
    private string _formattedProgress = "0%";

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

public class PeerItem
{
    public string Address { get; set; } = string.Empty;
    public string ClientApp { get; set; } = string.Empty;
    public string DownloadSpeed { get; set; } = "0 B/s";
    public string UploadSpeed { get; set; } = "0 B/s";
}
