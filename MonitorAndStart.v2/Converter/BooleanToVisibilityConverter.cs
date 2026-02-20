using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MonitorAndStart.v2.Converter
{
	[ValueConversion(typeof(bool), typeof(Visibility))]
	public class BooleanToVisibilityConverter : IValueConverter
	{
		// When false, return Collapsed; set to false to return Hidden instead.
		public bool CollapseWhenFalse { get; set; } = true;

		// Set true to invert behavior.
		public bool Invert { get; set; } = false;

		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			bool flag = false;
			if (value is bool b) flag = b;
			else if (value is bool nb) flag = nb;

			// parameter "invert" will flip result
			if (parameter is string ps && ps.Equals("invert", StringComparison.OrdinalIgnoreCase))
				flag = !flag;

			if (Invert) flag = !flag;

			if (flag) return Visibility.Visible;
			return CollapseWhenFalse ? Visibility.Collapsed : Visibility.Hidden;
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
		{
			if (value is Visibility v)
			{
				bool result = v == Visibility.Visible;

				if (parameter is string ps && ps.Equals("invert", StringComparison.OrdinalIgnoreCase))
					result = !result;

				if (Invert) result = !result;

				return result;
			}
			return false;
		}
	}
}