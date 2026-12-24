using System.Windows;
using System.Windows.Media.Animation;

namespace OficinaDiag.Components;

/// <summary>
/// Regras do movimento no programa. Quem anima deixa primeiro o estado final aplicado e só
/// depois pede o caminho até ele: com as animações do Windows desligadas não falta nada no ecrã.
/// </summary>
public static class Motion
{
    /// <summary>Só para as capturas automáticas; null segue as definições do Windows.</summary>
    public static bool? Override { get; set; }

    public static bool On =>
        Override ?? (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast);

    public static bool Allowed(UIElement element) => On && element.IsVisible;

    public static readonly IEasingFunction Out = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction InOut = Frozen(new CubicEase { EasingMode = EasingMode.EaseInOut });
    public static readonly IEasingFunction Pop = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 });

    /// <summary>Percorre os valores uma vez e devolve a propriedade ao valor que já tinha.</summary>
    public static void Play(IAnimatable target, DependencyProperty property, double from, double to,
        double milliseconds, double delay = 0, IEasingFunction? ease = null, Action? done = null)
    {
        var frames = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0)
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        frames.KeyFrames.Add(new EasingDoubleKeyFrame(to,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + milliseconds)), ease ?? Out));
        if (done is not null) frames.Completed += (_, _) => done();
        target.BeginAnimation(property, frames);
    }

    /// <summary>Movimento contínuo, a 30 imagens por segundo para não pesar em computadores fracos.</summary>
    public static void Loop(IAnimatable target, DependencyProperty property, AnimationTimeline animation)
    {
        animation.RepeatBehavior = RepeatBehavior.Forever;
        Timeline.SetDesiredFrameRate(animation, 30);
        target.BeginAnimation(property, animation);
    }

    public static void Stop(IAnimatable target, DependencyProperty property) => target.BeginAnimation(property, null);

    private static EasingFunctionBase Frozen(EasingFunctionBase ease)
    {
        ease.Freeze();
        return ease;
    }
}
