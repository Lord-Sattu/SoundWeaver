using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace Tantify.UI.Controls;

/// <summary>
/// Circular accent Play/Pause transport button with a concentric rotating arc ring shown while a track loads.
/// </summary>
public partial class PlayPauseButton : UserControl
{
    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<PlayPauseButton, bool>(nameof(IsPlaying));

    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<PlayPauseButton, bool>(nameof(IsLoading));

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<PlayPauseButton, ICommand?>(nameof(Command));

    public static readonly StyledProperty<double> ButtonSizeProperty =
        AvaloniaProperty.Register<PlayPauseButton, double>(nameof(ButtonSize), 44.0);

    public static readonly StyledProperty<double> IconSizeProperty =
        AvaloniaProperty.Register<PlayPauseButton, double>(nameof(IconSize), 20.0);

    public static readonly StyledProperty<Thickness> PlayIconMarginProperty =
        AvaloniaProperty.Register<PlayPauseButton, Thickness>(nameof(PlayIconMargin), new Thickness(2, 0, 0, 0));

    public static readonly DirectProperty<PlayPauseButton, CornerRadius> ButtonCornerRadiusProperty =
        AvaloniaProperty.RegisterDirect<PlayPauseButton, CornerRadius>(
            nameof(ButtonCornerRadius), o => o.ButtonCornerRadius);

    public static readonly DirectProperty<PlayPauseButton, double> RingSizeProperty =
        AvaloniaProperty.RegisterDirect<PlayPauseButton, double>(
            nameof(RingSize), o => o.RingSize);

    public static readonly DirectProperty<PlayPauseButton, double> RingThicknessProperty =
        AvaloniaProperty.RegisterDirect<PlayPauseButton, double>(
            nameof(RingThickness), o => o.RingThickness);

    private CornerRadius _buttonCornerRadius = new(22);
    private double _ringSize = 54.0;
    private double _ringThickness = 2.5;

    public PlayPauseButton()
    {
        InitializeComponent();
        UpdateDerivedGeometry(ButtonSize);
    }

    public bool IsPlaying
    {
        get => GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public double ButtonSize
    {
        get => GetValue(ButtonSizeProperty);
        set => SetValue(ButtonSizeProperty, value);
    }

    public double IconSize
    {
        get => GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    public Thickness PlayIconMargin
    {
        get => GetValue(PlayIconMarginProperty);
        set => SetValue(PlayIconMarginProperty, value);
    }

    public CornerRadius ButtonCornerRadius
    {
        get => _buttonCornerRadius;
        private set => SetAndRaise(ButtonCornerRadiusProperty, ref _buttonCornerRadius, value);
    }

    public double RingSize
    {
        get => _ringSize;
        private set => SetAndRaise(RingSizeProperty, ref _ringSize, value);
    }

    public double RingThickness
    {
        get => _ringThickness;
        private set => SetAndRaise(RingThicknessProperty, ref _ringThickness, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ButtonSizeProperty)
            UpdateDerivedGeometry(change.GetNewValue<double>());
    }

    private void UpdateDerivedGeometry(double size)
    {
        var clamped = Math.Max(24.0, size);
        ButtonCornerRadius = new CornerRadius(clamped / 2.0);
        RingSize = clamped + (clamped >= 52.0 ? 12.0 : 10.0);
        RingThickness = clamped >= 52.0 ? 3.0 : 2.5;
    }
}
