using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets;

namespace SecureFolderFS.Uno.Views.Vault
{
    /// <summary>
    /// Smooths the dashboard's layout changes: toggling edit mode, and adding, removing and reordering widgets.
    /// </summary>
    /// <remarks>
    /// Uses the FLIP technique. Widget positions are recorded before a change, and once the next layout pass
    /// has placed everything anew, each widget is offset back to where it was and animated into its new
    /// place. Everything is driven by render transforms and opacity, so layout itself runs only once.
    /// </remarks>
    public sealed partial class VaultOverviewPage
    {
        private const double MOVE_DURATION_MS = 320d;
        private const double FADE_DURATION_MS = 220d;
        private const double ENTRANCE_OFFSET = 12d;

        /// <summary>
        /// How long a recorded layout stays valid. A change that ends up not moving anything triggers no layout
        /// pass, so its recording would otherwise linger and later animate an unrelated change.
        /// </summary>
        private const long CAPTURE_LIFETIME_MS = 500L;

        private Dictionary<BaseWidgetViewModel, double>? _capturedLayout;
        private long _captureTimestamp;
        private bool _wasEditing;
        private Storyboard? _layoutStoryboard;

        private void WidgetsViewModel_PropertyChanging(object? sender, PropertyChangingEventArgs e)
        {
            if (e.PropertyName == nameof(WidgetsListViewModel.IsEditing))
                CaptureWidgetLayout();
        }

        /// <summary>
        /// Records where every widget is, for the next layout pass to animate from.
        /// </summary>
        /// <remarks>Must run before the change it animates, while the old layout is still in place.</remarks>
        private void CaptureWidgetLayout()
        {
            if (ViewModel is null || !AreAnimationsEnabled())
                return;

            // Replaces any recording still waiting for its layout pass. Positions only change when layout
            // runs, so two recordings taken before the same pass hold the same starting point anyway
            _wasEditing = ViewModel.WidgetsViewModel.IsEditing;
            _captureTimestamp = Environment.TickCount64;
            _capturedLayout = new();

            // Positions are read with any running animation included, so an interrupted animation
            // continues from where the widget is on screen rather than jumping
            foreach (var (widget, _, content) in EnumerateWidgetElements())
                _capturedLayout[widget] = GetTop(content);

            // LayoutUpdated comes after the arrange pass but before rendering, so the offsets set below
            // are in place before the new layout is ever drawn
            ContentPanel.LayoutUpdated -= ContentPanel_LayoutUpdated;
            ContentPanel.LayoutUpdated += ContentPanel_LayoutUpdated;
        }

        private void ContentPanel_LayoutUpdated(object? sender, object e)
        {
            ContentPanel.LayoutUpdated -= ContentPanel_LayoutUpdated;

            var capturedLayout = _capturedLayout;
            _capturedLayout = null;
            if (capturedLayout is null || ViewModel is null)
                return;

            if (Environment.TickCount64 - _captureTimestamp > CAPTURE_LIFETIME_MS)
                return;

            var isEditing = ViewModel.WidgetsViewModel.IsEditing;
            var enteredEditMode = isEditing && !_wasEditing;
            var leftEditMode = !isEditing && _wasEditing;

            // Stopping returns every animated value to its base value, which is what the new layout is measured at
            _layoutStoryboard?.Stop();
            var storyboard = new Storyboard();

            foreach (var (widget, root, content) in EnumerateWidgetElements())
            {
                var transform = GetTranslateTransform(root);
                transform.Y = 0d;

                if (capturedLayout.TryGetValue(widget, out var oldTop))
                {
                    // The widget and its frame move as one, keyed on the widget itself: the frame's own edge
                    // moves differently when it appears or disappears around the widget
                    var delta = oldTop - GetTop(content);
                    if (Math.Abs(delta) >= 0.5d)
                        AddMoveAnimation(storyboard, transform, delta);
                }
                else
                {
                    // Newly added
                    AddFadeAnimation(storyboard, root);
                    AddAnimation(storyboard, transform, "Y", ENTRANCE_OFFSET, 0d, FADE_DURATION_MS);
                }

                if (enteredEditMode)
                {
                    if (root.FindName("EditFrame") is UIElement editFrame)
                        AddFadeAnimation(storyboard, editFrame);

                    if (root.FindName("EditHeader") is UIElement editHeader)
                        AddFadeAnimation(storyboard, editHeader);
                }
            }

            // Sections that appear are eased in from the direction they sit in. Sections that disappear go
            // straight away, as their space is what the widgets above then move into
            if (enteredEditMode && WidgetGallery.Visibility == Visibility.Visible)
            {
                AddFadeAnimation(storyboard, WidgetGallery);
                AddAnimation(storyboard, GetTranslateTransform(WidgetGallery), "Y", -ENTRANCE_OFFSET, 0d, MOVE_DURATION_MS);
            }

            if (leftEditMode && VaultControlsPanel.Visibility == Visibility.Visible)
            {
                AddFadeAnimation(storyboard, VaultControlsPanel);
                AddAnimation(storyboard, GetTranslateTransform(VaultControlsPanel), "Y", ENTRANCE_OFFSET, 0d, MOVE_DURATION_MS);
            }

            if (storyboard.Children.Count == 0)
                return;

            _layoutStoryboard = storyboard;
            storyboard.Begin();
        }

        private IEnumerable<(BaseWidgetViewModel Widget, FrameworkElement Root, FrameworkElement Content)> EnumerateWidgetElements()
        {
            if (ViewModel is null)
                yield break;

            var widgets = ViewModel.WidgetsViewModel.Widgets;
            for (var i = 0; i < widgets.Count; i++)
            {
                if (WidgetsList.TryGetElement(i) is not FrameworkElement { DataContext: BaseWidgetViewModel widget } root)
                    continue;

                yield return (widget, root, root.FindName("WidgetContent") as FrameworkElement ?? root);
            }
        }

        private double GetTop(UIElement element)
        {
            return element.TransformToVisual(ContentPanel).TransformPoint(default).Y;
        }

        private static TranslateTransform GetTranslateTransform(UIElement element)
        {
            if (element.RenderTransform is TranslateTransform translateTransform)
                return translateTransform;

            translateTransform = new TranslateTransform();
            element.RenderTransform = translateTransform;

            return translateTransform;
        }

        private static void AddMoveAnimation(Storyboard storyboard, TranslateTransform transform, double from)
        {
            AddAnimation(storyboard, transform, "Y", from, 0d, MOVE_DURATION_MS);
        }

        private static void AddFadeAnimation(Storyboard storyboard, UIElement element)
        {
            AddAnimation(storyboard, element, "Opacity", 0d, 1d, FADE_DURATION_MS);
        }

        private static void AddAnimation(Storyboard storyboard, DependencyObject target, string property, double from, double to, double durationMs)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = TimeSpan.FromMilliseconds(durationMs),
                EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6d }
            };

            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }

        private static bool AreAnimationsEnabled()
        {
#if WINDOWS
            // Honours the system setting to reduce motion. The Skia runtime has no implementation of
            // this member - it exists only in Uno's reference assembly - so it is not called there
            try
            {
                return new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
            }
            catch (Exception)
            {
                return true;
            }
#else
            return true;
#endif
        }
    }
}
