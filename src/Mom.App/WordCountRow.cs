using System.ComponentModel;
using System.Globalization;

namespace Mom.App;

internal sealed class WordCountRow : INotifyPropertyChanged
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");
    private long _count;

    public WordCountRow(string keyword)
    {
        Keyword = keyword;
    }

    public string Keyword { get; }
    public string CountText => _count.ToString("N0", Culture);

    public long Count
    {
        set
        {
            if (_count != value)
            {
                _count = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
