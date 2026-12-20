using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace ClickDrop.App.Views;

/// <summary>Zippy's poses. Each one belongs to a moment, never to a list row or a button.</summary>
public enum Mood
{
    Hero,
    Wave,
    Scan,
    Paired,
    Fly,
    Search,
    Sleep,
    Offline,
    Guard,
    Review,
    Empty,
}

/// <summary>Loads the mascot images once and switches between them with a short fade.</summary>
public static class Zippy
{
    private static readonly Dictionary<Mood, ImageSource> Cache = new();

    public static ImageSource Image(Mood mood)
    {
        if (Cache.TryGetValue(mood, out ImageSource? cached)) return cached;
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/Assets/Zippy/{mood.ToString().ToLowerInvariant()}.png");
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        Cache[mood] = image;
        return image;
    }

    /// <summary>Shows <paramref name="mood"/> in <paramref name="target"/>, fading in when the pose changes.</summary>
    public static void Show(Image target, Mood mood)
    {
        if (target.Tag is Mood current && current == mood) return;
        bool first = target.Tag is null;
        target.Tag = mood;
        target.Source = Image(mood);
        if (first || !SystemParameters.ClientAreaAnimation) return;
        target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    /// <summary>A slow hover, only while the element is on screen and Windows animations are on.</summary>
    public static void Float(FrameworkElement target)
    {
        var shift = new TranslateTransform();
        target.RenderTransform = shift;
        var hover = new DoubleAnimation(4, -4, TimeSpan.FromSeconds(1.7))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(hover, 30);
        void Update()
        {
            bool run = target.IsVisible && SystemParameters.ClientAreaAnimation;
            shift.BeginAnimation(TranslateTransform.YProperty, run ? hover : null);
        }
        target.IsVisibleChanged += (_, _) => Update();
        Update();
    }
}
