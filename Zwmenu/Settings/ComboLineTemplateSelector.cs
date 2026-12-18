using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Zwmenu.Settings;

public sealed class ComboLineTemplateSelector : DataTemplateSelector
{
    public DataTemplate? ComboItem { get; set; }
    public DataTemplate? DataItem { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is ComboBoxItem ? ComboItem : DataItem;
}

public sealed class ComboTextWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double width = value is double d ? d : 0;
        double cut = 52;
        if (parameter is string text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            cut = parsed;
        return Math.Max(48, width - cut);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;
}
