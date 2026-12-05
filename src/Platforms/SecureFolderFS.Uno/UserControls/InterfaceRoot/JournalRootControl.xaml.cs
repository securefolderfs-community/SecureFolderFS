using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SecureFolderFS.Sdk.Extensions;
using SecureFolderFS.Sdk.Helpers;
using SecureFolderFS.Sdk.ViewModels.Controls.Widgets.Journal;
using SecureFolderFS.Sdk.ViewModels.Views.Vault;
using SecureFolderFS.Shared.Extensions;
using SecureFolderFS.UI.Enums;
using SecureFolderFS.Uno.AppModels;
using SecureFolderFS.Uno.Helpers;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace SecureFolderFS.Uno.UserControls.InterfaceRoot
{
    public sealed partial class JournalRootControl : UserControl
    {
        private bool _isSyncingMode;
        private JournalEntryViewModel? _menuEntry;

        public JournalViewModel? ViewModel
        {
            get => DataContext.TryCast<JournalViewModel>();
            set => DataContext = value;
        }

        public JournalRootControl(JournalViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;

            viewModel.PropertyChanged += ViewModel_PropertyChanged;
            viewModel.NewEntryStarted += ViewModel_NewEntryStarted;
            ActualThemeChanged += JournalRootControl_ActualThemeChanged;
            UnoThemeHelper.Instance.ActualThemeChanged += ThemeHelper_ActualThemeChanged;
            Preview.ImageResolver = ResolveImageAsync;
            KeyDown += JournalRootControl_KeyDown;
            Loaded += JournalRootControl_Loaded;
            Unloaded += JournalRootControl_Unloaded;
        }

        private void JournalRootControl_Loaded(object sender, RoutedEventArgs e)
        {
            StripTextBoxChrome(TitleBox);
            StripTextBoxChrome(BodyBox);
            ApplyPaperTheme();
            SyncMode();
        }

        private void JournalRootControl_Unloaded(object sender, RoutedEventArgs e)
        {
            Release();
        }

        /// <summary>
        /// Detaches this view from its view model, which outlives the window showing it.
        /// </summary>
        public void Release()
        {
            if (ViewModel is not null)
            {
                ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
                ViewModel.NewEntryStarted -= ViewModel_NewEntryStarted;
            }

            ActualThemeChanged -= JournalRootControl_ActualThemeChanged;
            UnoThemeHelper.Instance.ActualThemeChanged -= ThemeHelper_ActualThemeChanged;
            KeyDown -= JournalRootControl_KeyDown;
            Preview.ImageResolver = null;
        }

        private void JournalRootControl_ActualThemeChanged(FrameworkElement sender, object args)
        {
            ApplyPaperTheme();
        }

        private void ThemeHelper_ActualThemeChanged(object? sender, EventArgs e)
        {
            // A change of the system theme does not reach this control's own event on Uno, so the paper is
            // repainted when the main window changes theme. Deferred so that theme has settled by then
            DispatcherQueue.TryEnqueue(ApplyPaperTheme);
        }

        private void EntriesList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (ViewModel is not null && e.ClickedItem is JournalEntryViewModel entryViewModel)
                ViewModel.SelectedEntry = entryViewModel;
        }

        private void EntryMenu_Opening(object? sender, object e)
        {
            if (sender is not MenuFlyout menu)
                return;

            // One menu serves every entry, so it learns which one from the item it was opened on
            _menuEntry = (menu.Target as ContentControl)?.Content as JournalEntryViewModel ?? menu.Target?.DataContext as JournalEntryViewModel;

            foreach (var item in menu.Items.OfType<MenuFlyoutItem>())
            {
                switch (item.Tag)
                {
                    case "Reveal":
                        item.Text = "ShowInFileManager".ToLocalized(OperatingSystem.IsMacOS() ? "Finder".ToLocalized() : "FileExplorer".ToLocalized());
                        break;

                    case "Delete":
                        item.IsEnabled = ViewModel?.IsReadOnly == false;
                        break;
                }
            }
        }

        private void EntryMenuOpenExternally_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.OpenEntryExternallyCommand.Execute(_menuEntry);
        }

        private void EntryMenuReveal_Click(object sender, RoutedEventArgs e)
        {
            ViewModel?.RevealEntryCommand.Execute(_menuEntry);
        }

        private async void EntryMenuDelete_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is null || _menuEntry is not { } entry)
                return;

            // The menu has no room for the confirmation the toolbar's delete button shows, so it asks in a dialog
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = entry.Title,
                Content = "DeleteEntryConfirmation".ToLocalized(),
                PrimaryButtonText = "Delete".ToLocalized(),
                CloseButtonText = "Cancel".ToLocalized(),
                DefaultButton = ContentDialogButton.Close
            };

            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await ViewModel.DeleteEntryItemCommand.ExecuteAsync(entry);
        }

        private async void InsertImage_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is null || ViewModel.IsReadOnly || ViewModel.IsPreviewing)
                return;

            // The picker takes focus, so the place to insert at is taken beforehand
            var start = BodyBox.SelectionStart;
            var length = BodyBox.SelectionLength;

            var image = await ViewModel.PickImageAsync();
            if (image is not { } picked || ViewModel.IsPreviewing)
                return;

            ApplyEdit(MarkdownFormattingHelpers.InsertImage(GetBodyText(), start, length, picked.Description, picked.Link));
        }

        private async Task<ImageSource?> ResolveImageAsync(string link)
        {
            if (ViewModel is null)
                return null;

            return await ViewModel.LoadImageAsync(link) is ImageBitmap bitmap ? bitmap.Source : null;
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(JournalViewModel.IsPreviewing))
                SyncMode();
        }

        private void ViewModel_NewEntryStarted(object? sender, EventArgs e)
        {
            // A new page starts at its title, like a fresh diary page
            DispatcherQueue.TryEnqueue(() => TitleBox.Focus(FocusState.Programmatic));
        }

        private void ModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isSyncingMode || ViewModel is null)
                return;

            ViewModel.IsPreviewing = ModeSelector.SelectedIndex == 1;
        }

        private void DeleteConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            DeleteFlyout.Hide();
        }

        private void TitleBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            // The title is a single line, so Enter moves on to the body, as it would to the next line of a page
            if (e.Key != VirtualKey.Enter || ViewModel?.IsPreviewing != false)
                return;

            e.Handled = true;
            BodyBox.Focus(FocusState.Keyboard);
            BodyBox.Select(0, 0);
        }

        private void BodyBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (ViewModel is null || ViewModel.IsReadOnly)
                return;

            if (e.Key == VirtualKey.Enter && !IsKeyDown(VirtualKey.Shift) && BodyBox.SelectionLength == 0)
            {
                if (MarkdownFormattingHelpers.ContinueList(GetBodyText(), BodyBox.SelectionStart) is { } edit)
                {
                    ApplyEdit(edit);
                    e.Handled = true;
                }

                return;
            }

            if (!IsShortcutModifierDown())
                return;

            e.Handled = e.Key switch
            {
                VirtualKey.B => Format(static (text, start, length) => MarkdownFormattingHelpers.ToggleInline(text, start, length, "**")),
                VirtualKey.I => Format(static (text, start, length) => MarkdownFormattingHelpers.ToggleInline(text, start, length, "_")),
                VirtualKey.K => Format(MarkdownFormattingHelpers.InsertLink),
                _ => false
            };
        }

        private void JournalRootControl_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.N && IsShortcutModifierDown() && ViewModel?.NewEntryCommand.CanExecute(null) == true)
            {
                e.Handled = true;
                ViewModel.NewEntryCommand.Execute(null);
            }
        }

        private void FormatBold_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleInline(t, s, l, "**"));
        private void FormatItalic_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleInline(t, s, l, "_"));
        private void FormatStrikethrough_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleInline(t, s, l, "~~"));
        private void FormatHeading_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "# ", MarkdownFormattingHelpers.HeadingPrefixes));
        private void FormatSubheading_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "## ", MarkdownFormattingHelpers.HeadingPrefixes));
        private void FormatBulletedList_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "- ", MarkdownFormattingHelpers.ListPrefixes));
        private void FormatNumberedList_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "1. ", MarkdownFormattingHelpers.ListPrefixes));
        private void FormatChecklist_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "- [ ] ", MarkdownFormattingHelpers.ListPrefixes));
        private void FormatQuote_Click(object sender, RoutedEventArgs e) => Format(static (t, s, l) => MarkdownFormattingHelpers.ToggleLinePrefix(t, s, l, "> ", MarkdownFormattingHelpers.QuotePrefixes));
        private void FormatCode_Click(object sender, RoutedEventArgs e) => Format(MarkdownFormattingHelpers.ToggleCode);
        private void FormatLink_Click(object sender, RoutedEventArgs e) => Format(MarkdownFormattingHelpers.InsertLink);
        private void FormatDivider_Click(object sender, RoutedEventArgs e) => Format(MarkdownFormattingHelpers.InsertDivider);

        private bool Format(Func<string, int, int, TextEdit> format)
        {
            if (ViewModel is null || ViewModel.IsReadOnly || ViewModel.IsPreviewing)
                return false;

            ApplyEdit(format(GetBodyText(), BodyBox.SelectionStart, BodyBox.SelectionLength));
            return true;
        }

        private void ApplyEdit(TextEdit edit)
        {
            // Goes through the binding like typing does, so the edit is autosaved as well
            BodyBox.Text = edit.Text;
            BodyBox.Focus(FocusState.Programmatic);
            BodyBox.Select(edit.SelectionStart, edit.SelectionLength);
        }

        private string GetBodyText()
        {
            // Text boxes report line breaks as '\r'. Swapping them one for one keeps the selection offsets valid
            return BodyBox.Text.Replace('\r', '\n');
        }

        private void SyncMode()
        {
            if (ViewModel is null)
                return;

            _isSyncingMode = true;
            try
            {
                ModeSelector.SelectedIndex = ViewModel.IsPreviewing ? 1 : 0;
            }
            finally
            {
                _isSyncingMode = false;
            }

            // Formatting only applies to the Markdown being written, never to the preview or to a read-only vault
            FormattingButtons.Visibility = ViewModel.IsPreviewing || ViewModel.IsReadOnly ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ApplyPaperTheme()
        {
            // Assigned from code: custom brushes defined in theme dictionaries do not resolve on Uno
            // The theme helper knows the app's theme even when this window has not caught up with it yet
            var isDark = UnoThemeHelper.Instance.ActualTheme == ThemeType.Dark;

            Paper.Background = Brush(isDark ? Color.FromArgb(255, 0x25, 0x22, 0x1E) : Color.FromArgb(255, 0xFB, 0xF8, 0xF1));
            Paper.BorderBrush = Brush(isDark ? Color.FromArgb(255, 0x38, 0x33, 0x2C) : Color.FromArgb(255, 0xE8, 0xE1, 0xD3));
            TitleRule.Background = Brush(isDark ? Color.FromArgb(255, 0x3D, 0x37, 0x2F) : Color.FromArgb(255, 0xE3, 0xDA, 0xCB));
            Preview.SubtleBrush = Brush(isDark ? Color.FromArgb(255, 0x30, 0x2C, 0x26) : Color.FromArgb(255, 0xF1, 0xEB, 0xDF));
            Preview.AccentBrush = Brush(isDark ? Color.FromArgb(255, 0xD2, 0xA7, 0x76) : Color.FromArgb(255, 0x94, 0x65, 0x3A));

            static SolidColorBrush Brush(Color color) => new(color);
        }

        private static void StripTextBoxChrome(TextBox textBox)
        {
            // The fields sit directly on the page, without a box or a focus underline. These state visuals only
            // pick up overrides set as flat resources on the control itself (see the Uno styling limits)
            var transparent = new SolidColorBrush(Colors.Transparent);
            foreach (var key in new[]
                     {
                         "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled",
                         "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushDisabled"
                     })
            {
                textBox.Resources[key] = transparent;
            }

            textBox.Resources["TextControlBorderThemeThickness"] = new Thickness(0d);
            textBox.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0d);
        }

        private static bool IsShortcutModifierDown()
        {
            // Command on macOS (either of them), Control elsewhere
            return OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()
                ? IsKeyDown(VirtualKey.LeftWindows) || IsKeyDown(VirtualKey.RightWindows)
                : IsKeyDown(VirtualKey.Control);
        }

        private static bool IsKeyDown(VirtualKey key)
        {
            return InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        }
    }
}
