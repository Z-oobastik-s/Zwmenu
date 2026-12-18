using System.Windows;
using System.Windows.Media;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    private PetInk? _petPreview;

    private void FillPet()
    {
        TrayPaint.HideBars(PagePet);
        var pet = DeskPetStore.Current;
        PetBox.IsChecked = pet.Enabled;
        PetRoam.IsChecked = pet.Roam;
        EnsurePetPreview();
        PaintPetKind(PetDraw.KindId(PetDraw.KindOf(pet.Kind)));
    }

    private void EnsurePetPreview()
    {
        if (_petPreview != null || PetPreviewHost == null)
            return;
        _petPreview = new PetInk
        {
            Width = 160,
            Height = 146,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        PetPreviewHost.Child = _petPreview;
    }

    private void PaintPetKind(string id)
    {
        PaintPetChip(PetKindTooth, id == "tooth");
        PaintPetChip(PetKindFang, id == "fang");
        PaintPetChip(PetKindWing, id == "wing");
        if (_petPreview != null)
        {
            _petPreview.Pose.Kind = PetDraw.KindOf(id);
            _petPreview.Pose.Born = 1;
            _petPreview.InvalidateVisual();
        }
        PetKindHint.Text = id switch
        {
            "fang" => "Персиковый, с мягкими ушками и большими зубами.",
            "wing" => "Небесный, с перьями на крыльях и маленькими клыками.",
            _ => "Сливовый, с острыми ушками, рожками и двумя клыками."
        };
    }

    private static void PaintPetChip(System.Windows.Controls.Button button, bool on)
    {
        button.Background = new SolidColorBrush(on
            ? Color.FromRgb(0x1E, 0x3A, 0x36)
            : Color.FromRgb(0x1C, 0x21, 0x28));
        button.Foreground = new SolidColorBrush(on
            ? Color.FromRgb(0x6E, 0xE0, 0xC4)
            : Color.FromRgb(0xEC, 0xEF, 0xF3));
        button.BorderBrush = new SolidColorBrush(on
            ? Color.FromArgb(0x66, 0x6E, 0xE0, 0xC4)
            : Color.FromRgb(0x2A, 0x31, 0x3A));
        button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnPetKind(object sender, RoutedEventArgs e)
    {
        if (_suspend || sender is not System.Windows.Controls.Button button)
            return;
        string id = PetDraw.KindId(PetDraw.KindOf(button.Tag as string));
        var pet = DeskPetStore.Current;
        pet.Kind = id;
        DeskPetStore.Save(pet);
        PaintPetKind(id);
        DeskPetWindow.SetKind(id);
        Note(id switch
        {
            "fang" => "Теперь на столе Клыкаш.",
            "wing" => "Теперь на столе Крылыш.",
            _ => "Теперь на столе Зубастик."
        });
    }

    private void OnPetEnabled(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var pet = DeskPetStore.Current;
        pet.Enabled = PetBox.IsChecked == true;
        DeskPetStore.Save(pet);
        DeskPetWindow.SetEnabled(pet.Enabled);
        Note(pet.Enabled ? "Зверёк на столе." : "Зверёк спрятан.");
    }

    private void OnPetRoam(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var pet = DeskPetStore.Current;
        pet.Roam = PetRoam.IsChecked == true;
        DeskPetStore.Save(pet);
        DeskPetWindow.SetRoam(pet.Roam);
        Note(pet.Roam ? "Зверёк иногда гуляет по экрану." : "Зверёк сидит там, где его оставили.");
    }
}
