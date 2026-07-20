using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.DependencyInjection;
namespace HyPlayer.Classes
{
    public partial class BrushManagement : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        private void NotifyPropertyChanged([CallerMemberName] String propertyName = "")
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
        private Color? karaokAccentBrush;
        private SolidColorBrush? accentBrush;
        private SolidColorBrush? idleBrush;
        public Color KaraokAccentBrush
        {
            get
            {
                if (Ioc.Default.GetRequiredService<Setting>().karaokLyricFocusingColor is not null)
                {
                    return Ioc.Default.GetRequiredService<Setting>().karaokLyricFocusingColor!.Value;
                }
                return karaokAccentBrush ?? GetThemeBrush("TextFillColorPrimaryBrush", Colors.White).Color;
            }
            set
            {
                karaokAccentBrush = value;
                NotifyPropertyChanged();
            }
        }

        public ThemeVariant AccentTheme => IsBright ? ThemeVariant.Light : ThemeVariant.Dark;

        public bool IsBright
        {
            get => isBright;
            set
            {
                isBright = value;
                NotifyPropertyChanged();
                NotifyPropertyChanged(nameof(AccentTheme));
                NotifyPropertyChanged(nameof(AccentBrush));
                NotifyPropertyChanged(nameof(IdleBrush));
            }
        }

        private bool isBright;

        public SolidColorBrush AccentBrush
        {
            get

            {
                if (Ioc.Default.GetRequiredService<Setting>().pureLyricFocusingColor is not null)
                {
                    return new SolidColorBrush(Ioc.Default.GetRequiredService<Setting>().pureLyricFocusingColor.Value);
                }

                return accentBrush ?? GetThemeBrush("TextFillColorPrimaryBrush", Colors.White);
            }
            set
            {
                accentBrush = value;
                NotifyPropertyChanged();
            }
        }
        public SolidColorBrush IdleBrush
        {
            get
            {
                if (Ioc.Default.GetRequiredService<Setting>().pureLyricIdleColor is not null)
                {
                    return new SolidColorBrush(Ioc.Default.GetRequiredService<Setting>().pureLyricIdleColor.Value);
                }

                return idleBrush ?? GetThemeBrush("TextFillColorTertiaryBrush", Colors.Gray);
            }
            set
            {
                idleBrush = value;
                NotifyPropertyChanged();
            }
        }

        private static SolidColorBrush GetThemeBrush(string resourceKey, Color fallbackColor)
        {
            if (Application.Current?.TryGetResource(
                    resourceKey,
                    Application.Current.ActualThemeVariant,
                    out var resource) == true && resource is ISolidColorBrush brush)
                return new SolidColorBrush(brush.Color);

            return new SolidColorBrush(fallbackColor);
        }

    }
}
