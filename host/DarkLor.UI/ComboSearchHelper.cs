using System.Windows.Forms;
using DarkLor.Core.Catalog;

namespace DarkLor.UI;

// Editable ComboBox live-search & multi-token autocomplete (modeled after MiChangerPro's
// DeviceFilterSuggestions, supporting comma/semicolon/pipe multi-selection and live filtering).
public static class ComboSearchHelper
{
    private static readonly char[] Separators = [',', ';', '|'];
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static void Attach(
        ComboBox box,
        Func<IEnumerable<string>> getAllItems,
        bool multiToken = false,
        int maxSuggestions = 120)
    {
        box.DropDownStyle = ComboBoxStyle.DropDown;
        box.MaxDropDownItems = 14;
        box.IntegralHeight = false;

        bool internalUpdate = false;

        void Populate(string rawText, bool filterByTypedTerm)
        {
            if (internalUpdate) return;
            string prefix = string.Empty;
            string term = rawText.Trim();

            if (multiToken)
            {
                int start = rawText.LastIndexOfAny(Separators) + 1;
                while (start < rawText.Length && char.IsWhiteSpace(rawText[start])) start++;
                prefix = rawText[..start];
                term = filterByTypedTerm ? rawText[start..].Trim() : string.Empty;
            }
            else if (!filterByTypedTerm)
            {
                term = string.Empty;
            }

            if (term.Equals("All", StringComparison.OrdinalIgnoreCase)
                || term.Equals("Tất cả", StringComparison.OrdinalIgnoreCase) || term == "*")
                term = string.Empty;

            var all = getAllItems();
            IEnumerable<string> filtered = string.IsNullOrEmpty(term)
                ? all
                : all.Where(item => VietnameseTextMatcher.MatchesContains(item, term))
                     .OrderBy(item => VietnameseTextMatcher.MatchesStartsWith(item, term) ? 0 : 1)
                     .ThenBy(item => item, Comparer);

            var choices = filtered
                .Distinct(Comparer)
                .Take(maxSuggestions)
                .Select(item => multiToken && prefix.Length > 0 ? prefix + item : item)
                .ToArray();

            int selStart = box.SelectionStart;
            int selLen = box.SelectionLength;

            internalUpdate = true;
            box.BeginUpdate();
            try
            {
                box.Items.Clear();
                if (choices.Length > 0)
                    box.Items.AddRange(choices);
                if (box.Text != rawText)
                    box.Text = rawText;
                if (box.IsHandleCreated)
                    box.Select(Math.Min(selStart, box.Text.Length), Math.Min(selLen, Math.Max(0, box.Text.Length - selStart)));
            }
            finally
            {
                box.EndUpdate();
                internalUpdate = false;
            }
        }

        box.DropDown += (_, _) =>
        {
            if (!internalUpdate)
                Populate(box.Text, filterByTypedTerm: false);
        };

        box.TextUpdate += (_, _) =>
        {
            if (internalUpdate) return;
            var currentText = box.Text;
            var selStart = box.SelectionStart;
            var selLen = box.SelectionLength;
            Populate(currentText, filterByTypedTerm: true);
            if (box.IsHandleCreated && box.Focused)
            {
                internalUpdate = true;
                try
                {
                    box.DroppedDown = box.Items.Count > 0;
                    Cursor.Current = Cursors.Default;
                    if (box.Text != currentText)
                        box.Text = currentText;
                    box.Select(Math.Min(selStart, box.Text.Length), Math.Min(selLen, Math.Max(0, box.Text.Length - selStart)));
                }
                finally
                {
                    internalUpdate = false;
                }
            }
        };

        // Initial population so programmatic SelectedIndex / Items inspection works immediately.
        Populate(box.Text, filterByTypedTerm: false);
    }
}
