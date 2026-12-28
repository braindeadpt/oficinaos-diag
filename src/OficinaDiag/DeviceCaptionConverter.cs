using System.Globalization;
using System.Windows.Data;
using OficinaDiag.Devices;
using OficinaDiag.Presentation;

namespace OficinaDiag;

public sealed class DeviceCaptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DetectedDevice device ? DeviceCaption.Label(device.Label, device.Id) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
