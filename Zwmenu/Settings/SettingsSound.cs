using System.Windows;
using System.Windows.Controls;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    private void FillBootSound()
    {
        TrayPaint.HideBars(PageSound);
        var sound = BootSoundStore.Current;
        BootSoundBox.IsChecked = sound.Enabled;
        BootSoundSlider.Value = sound.Volume;
        BootSoundVolumeLabel.Text = sound.Volume + "%";
        var names = BootSound.TrackNames();
        BootSoundTracks.Text = names.Count == 0
            ? "В папке программы треков нет."
            : string.Join(Environment.NewLine, names);
    }

    private void OnBootSoundEnabled(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var sound = BootSoundStore.Current;
        sound.Enabled = BootSoundBox.IsChecked == true;
        BootSoundStore.Save(sound);
        if (!sound.Enabled)
            BootSound.Stop();
        Note(sound.Enabled ? "Звук запуска включён." : "Звук запуска выключен.");
    }

    private void OnBootSoundVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int volume = (int)Math.Round(BootSoundSlider.Value);
        BootSoundVolumeLabel.Text = volume + "%";
        if (_suspend)
            return;
        var sound = BootSoundStore.Current;
        sound.Volume = volume;
        BootSoundStore.Save(sound);
        BootSound.SetVolume(volume);
    }

    private void OnBootSoundPreview(object sender, RoutedEventArgs e)
    {
        string? name = BootSound.PlayPreview();
        Note(name == null ? "Трек не найден." : "Сейчас: " + name);
    }

    private void OnBootSoundStop(object sender, RoutedEventArgs e)
    {
        BootSound.Stop();
        Note("Трек остановлен.");
    }
}
