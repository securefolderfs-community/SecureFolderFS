#if HAS_UNO_SKIA
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SecureFolderFS.Sdk.Helpers;
using Windows.System;

namespace SecureFolderFS.Uno.Platforms.Desktop.Helpers
{
    /// <summary>
    /// Corrects how text boxes of the Skia runtime respond to the keyboard, until the Uno version in use does.
    /// </summary>
    /// <remarks>
    /// Uno 6.6 has three faults here, which this works around by rewriting a key event just before the text box
    /// processes it, so that the text box itself performs the intended action:
    /// <list type="bullet">
    /// <item>A key handled by the app (e.g. Enter continuing a list) is still processed by the text box as well.
    /// WinUI leaves a key handled during PreviewKeyDown alone.</item>
    /// <item>Command and Control shortcuts that are not text commands type their letter, or a control character.</item>
    /// <item>On macOS, Command and Option arrow keys move by the wrong amount (Command+Left by a word, Command+Right
    /// and Option+Left by a character), and Command+Shift+Z undoes instead of redoing.</item>
    /// </list>
    /// The rewrite relies on Uno internals that are verified to exist when this type is first used; without them,
    /// keys are left to Uno unchanged. Revisit when upgrading Uno: 6.7.65 fixes the arrow keys and the shortcut
    /// letters (but not the handled keys).
    /// </remarks>
    internal static class TextBoxKeyboardHelper
    {
        private const BindingFlags INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly ConditionalWeakTable<TextBox, object> AttachedTextBoxes = new();
        private static readonly FieldInfo? KeyField = typeof(KeyRoutedEventArgs).GetField("<Key>k__BackingField", INSTANCE);
        private static readonly FieldInfo? ModifiersField = typeof(KeyRoutedEventArgs).GetField("<KeyboardModifiers>k__BackingField", INSTANCE);
        private static readonly FieldInfo? UnicodeKeyField = typeof(KeyRoutedEventArgs).GetField("<UnicodeKey>k__BackingField", INSTANCE);
        private static readonly MethodInfo? SelectInternalMethod = typeof(TextBox).GetMethod("SelectInternal", INSTANCE, [ typeof(int), typeof(int) ]);
        private static readonly PropertyInfo? TextBoxViewProperty = typeof(TextBox).GetProperty("TextBoxView", INSTANCE);
        private static readonly PropertyInfo? ParsedTextProperty = typeof(TextBlock).GetProperty("ParsedText", INSTANCE);
        private static readonly bool IsAvailable = KeyField is not null && ModifiersField is not null && UnicodeKeyField is not null;

        /// <summary>
        /// Applies the corrections to every text box that gets focus within <paramref name="root"/>.
        /// </summary>
        /// <param name="root">The content of a window.</param>
        public static void Register(UIElement? root)
        {
            if (!IsAvailable || root is null)
                return;

            root.GotFocus += Root_GotFocus;
        }

        private static void Root_GotFocus(object sender, RoutedEventArgs e)
        {
            // Attached on first focus, after the text box's own handlers, so that this one runs last
            if (e.OriginalSource is not TextBox textBox || AttachedTextBoxes.TryGetValue(textBox, out _))
                return;

            AttachedTextBoxes.Add(textBox, new());
            textBox.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(TextBox_PreviewKeyDown), true);
        }

        private static void TextBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (sender is not TextBox textBox)
                return;

            try
            {
                // The app has acted on the key already - the text box must not act on it too
                if (e.Handled)
                {
                    Rewrite(e, VirtualKey.Shift, VirtualKeyModifiers.None);
                    return;
                }

                var modifiers = (VirtualKeyModifiers)ModifiersField!.GetValue(e)!;
                if (OperatingSystem.IsMacOS() && TryApplyAppleConventions(textBox, e, modifiers))
                    return;

                // Shortcuts never type text. AltGr (Control+Alt) does, on keyboards that have it
                var isAltGr = !OperatingSystem.IsMacOS() && modifiers.HasFlag(VirtualKeyModifiers.Control) && modifiers.HasFlag(VirtualKeyModifiers.Menu);
                var isShortcut = modifiers.HasFlag(VirtualKeyModifiers.Control) || modifiers.HasFlag(VirtualKeyModifiers.Windows);
                if (isShortcut && !isAltGr)
                    UnicodeKeyField!.SetValue(e, null);
            }
            catch (Exception)
            {
                // The key is left to Uno, as if this helper did not exist
            }
        }

        private static bool TryApplyAppleConventions(TextBox textBox, KeyRoutedEventArgs e, VirtualKeyModifiers modifiers)
        {
            var command = modifiers.HasFlag(VirtualKeyModifiers.Windows);
            var option = modifiers.HasFlag(VirtualKeyModifiers.Menu);
            var control = modifiers.HasFlag(VirtualKeyModifiers.Control);
            var shift = modifiers & VirtualKeyModifiers.Shift;

            // Uno moves by word on Command+Left and to the line start on Home - the targets are swapped onto them
            if (command && !option && !control)
            {
                switch (e.Key)
                {
                    case VirtualKey.Left:
                        return Rewrite(e, VirtualKey.Home, shift);

                    case VirtualKey.Right:
                        return Rewrite(e, VirtualKey.End, shift);

                    case VirtualKey.Back:
                        return DeleteToLineEdge(textBox, e, toStart: true);

                    case VirtualKey.Delete:
                        return DeleteToLineEdge(textBox, e, toStart: false);

                    case VirtualKey.Z when shift != 0:
                        return Rewrite(e, VirtualKey.Y, VirtualKeyModifiers.Windows);
                }

                return false;
            }

            if (option && !command && !control)
            {
                switch (e.Key)
                {
                    case VirtualKey.Left:
                        return Rewrite(e, VirtualKey.Left, VirtualKeyModifiers.Windows | shift);

                    case VirtualKey.Up:
                    case VirtualKey.Down:
                        return MoveByParagraph(textBox, e, up: e.Key == VirtualKey.Up, extend: shift != 0);
                }

                return false;
            }

            // The Emacs keys that macOS text fields understand
            if (control && !command && !option)
            {
                return e.Key switch
                {
                    VirtualKey.A => Rewrite(e, VirtualKey.Home, shift),
                    VirtualKey.E => Rewrite(e, VirtualKey.End, shift),
                    VirtualKey.B => Rewrite(e, VirtualKey.Left, shift),
                    VirtualKey.F => Rewrite(e, VirtualKey.Right, shift),
                    VirtualKey.P => Rewrite(e, VirtualKey.Up, shift),
                    VirtualKey.N => Rewrite(e, VirtualKey.Down, shift),
                    VirtualKey.D => Rewrite(e, VirtualKey.Delete, VirtualKeyModifiers.None),
                    VirtualKey.H => Rewrite(e, VirtualKey.Back, VirtualKeyModifiers.None),
                    VirtualKey.K => DeleteToLineEdge(textBox, e, toStart: false),
                    _ => false
                };
            }

            return false;
        }

        private static bool DeleteToLineEdge(TextBox textBox, KeyRoutedEventArgs e, bool toStart)
        {
            var deleteKey = toStart ? VirtualKey.Back : VirtualKey.Delete;

            // A selection is deleted on its own. At the edge of a line, the line break goes, joining the lines
            if (textBox.SelectionLength == 0 && !textBox.IsReadOnly)
            {
                var caret = textBox.SelectionStart;
                var target = toStart ? GetLineStart(textBox, caret) : GetLineEnd(textBox, caret);
                if (target != caret)
                    textBox.Select(Math.Min(caret, target), Math.Abs(target - caret));
            }

            return Rewrite(e, deleteKey, VirtualKeyModifiers.None);
        }

        private static bool MoveByParagraph(TextBox textBox, KeyRoutedEventArgs e, bool up, bool extend)
        {
            var text = textBox.Text;
            var start = textBox.SelectionStart;
            var end = start + textBox.SelectionLength;

            // Without knowing which end of a selection is active, it grows away from the end it is extended towards
            var (anchor, caret) = up ? (end, start) : (start, end);
            var target = up ? TextNavigationHelpers.GetParagraphStart(text, caret) : TextNavigationHelpers.GetParagraphEnd(text, caret);

            if (extend)
                Select(textBox, anchor, target - anchor);
            else
                textBox.Select(target, 0);

            // The text box has nothing left to do
            e.Handled = true;
            return Rewrite(e, VirtualKey.Shift, VirtualKeyModifiers.None);
        }

        private static int GetLineStart(TextBox textBox, int index)
        {
            // The visual line, which wrapping may start in the middle of a paragraph
            return GetVisualLine(textBox, index) is { } line
                ? line.Start
                : TextNavigationHelpers.GetLineStart(textBox.Text, index);
        }

        private static int GetLineEnd(TextBox textBox, int index)
        {
            var text = textBox.Text;
            if (GetVisualLine(textBox, index) is not { } line)
                return TextNavigationHelpers.GetLineEnd(text, index);

            // A line includes its line break, which its end stops before (as the End key does)
            var end = line.Start + line.Length;
            if (line.Length > 0 && end <= text.Length && text[end - 1] is '\r' or '\n')
                end--;

            return end;
        }

        private static (int Start, int Length)? GetVisualLine(TextBox textBox, int index)
        {
            if (TextBoxViewProperty?.GetValue(textBox) is not { } textBoxView)
                return null;

            if (textBoxView.GetType().GetProperty("DisplayBlock", INSTANCE)?.GetValue(textBoxView) is not TextBlock displayBlock)
                return null;

            if (ParsedTextProperty?.GetValue(displayBlock) is not { } parsedText)
                return null;

            if (parsedText.GetType().GetMethod("GetLineAt", INSTANCE, [ typeof(int) ])?.Invoke(parsedText, [ index ]) is not ITuple line || line.Length < 2)
                return null;

            return ((int)line[0]!, (int)line[1]!);
        }

        private static void Select(TextBox textBox, int start, int length)
        {
            // A negative length keeps the caret at the start, so the selection carries on growing from there
            if (SelectInternalMethod is not null)
                SelectInternalMethod.Invoke(textBox, [ start, length ]);
            else
                textBox.Select(Math.Min(start, start + length), Math.Abs(length));
        }

        private static bool Rewrite(KeyRoutedEventArgs e, VirtualKey key, VirtualKeyModifiers modifiers)
        {
            KeyField!.SetValue(e, key);
            ModifiersField!.SetValue(e, modifiers);
            UnicodeKeyField!.SetValue(e, null);
            return true;
        }
    }
}
#endif
