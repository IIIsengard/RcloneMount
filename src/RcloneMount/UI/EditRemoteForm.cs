using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    public class EditRemoteForm : Form
    {
        // Rclone accepts letters, digits, spaces, and most punctuation in remote names — the only
        // hard exclusions are the ones that would confuse the CLI: ':' (remote/path separator),
        // path separators, and quote/wildcard chars. Leading/trailing whitespace is trimmed.
        private static readonly Regex ValidNameRegex = new(@"^[^:\\/?*""<>|]+$", RegexOptions.Compiled);

        private readonly RcloneProvider provider;
        private readonly bool isEdit;
        private readonly IReadOnlySet<string> takenNames;
        private readonly Dictionary<string, string> initialValues;
        private readonly Dictionary<string, string> workingValues;

        private readonly TextBox txtName;
        private readonly string nameLockedReason;
        private readonly Label lblType;
        private readonly CheckBox chkShowAdvanced;
        private readonly Panel panelFields;
        private readonly Panel? panelOAuthBanner;
        private readonly Button btnOk;
        private readonly Button btnCancel;

        private readonly Dictionary<string, FieldBinding> bindings = new(StringComparer.Ordinal);
        private string currentSubProvider = string.Empty;

        public string RemoteName => txtName.Text.Trim();

        // Overrides the initial name after construction. Duplicate flow uses this to
        // seed a "<source> copy" suggestion without having to plumb another optional
        // constructor argument.
        public void PresetRemoteName(string name)
        {
            if (name is null) return;
            txtName.Text = name;
            txtName.SelectionStart = txtName.TextLength;
            txtName.SelectionLength = 0;
        }
        public Dictionary<string, string> ResultValues { get; private set; } = new(StringComparer.Ordinal);
        public HashSet<string> PasswordFieldsSet { get; } = new(StringComparer.Ordinal);
        // Schema keys that were present in the incoming rclone.conf but whose Provider
        // filter excludes the (now current) sub-provider — i.e. options belonging to a
        // different s3 flavour / webdav vendor than the one selected now. `rclone config
        // update` only adds/overwrites keys, so these otherwise linger. Populated in
        // BtnOk_Click after the user commits.
        public HashSet<string> KeysToPrune { get; } = new(StringComparer.Ordinal);
        // Rclone's OAuth backends expose a `token` option (usually hidden). Detect from schema
        // so we pick up new/community backends automatically as rclone adds them.
        public bool RequiresOAuth => provider.Options.Any(o =>
            string.Equals(o.Name, "token", StringComparison.OrdinalIgnoreCase));

        private const string LockedNameReason =
            "rclone.conf is encrypted, so the name can't be changed here. Rename with 'rclone config' in the rclone terminal.";

        public EditRemoteForm(RcloneProvider provider,
                              IReadOnlyDictionary<string, string>? existing,
                              string? existingName,
                              IEnumerable<string> takenRemoteNames,
                              bool lockName = false,
                              IReadOnlyList<string>? dependents = null)
        {
            this.provider = provider;
            initialValues = existing is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(existing, StringComparer.Ordinal);
            workingValues = new Dictionary<string, string>(initialValues, StringComparer.Ordinal);
            isEdit = existingName is not null;
            takenNames = takenRemoteNames.ToHashSet(StringComparer.Ordinal);
            // rclone's own rename leaves wrapping remotes on the old name, and this app cannot rewrite them here.
            nameLockedReason = dependents is { Count: > 0 }
                ? $"{LockedNameReason} Then change these accounts, which point at it: {string.Join(", ", dependents)}."
                : LockedNameReason;

            Icon = AppIcon.Get();
            Text = isEdit ? $"Edit account — {existingName}" : $"New account — {ProviderVisuals.FriendlyType(provider)}";
            ClientSize = new Size(720, 620);
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(600, 480);

            // Name field is created here but positioned inside panelFields by RebuildFields —
            // that way it visually sits with the provider options rather than floating at the
            // top of the dialog.
            txtName = new TextBox
            {
                Width = 260,
                Text = existingName ?? "",
                // Read-only rather than disabled: still focusable, so screen readers reach the reason.
                ReadOnly = lockName,
                AccessibleDescription = lockName ? nameLockedReason : null,
            };
            // Land the cursor at the end without a selection highlight when this box gets
            // focus, so pre-filled names read as normal dark text instead of a bright-blue
            // system-selection block.
            txtName.GotFocus += (_, _) =>
            {
                txtName.SelectionStart = txtName.TextLength;
                txtName.SelectionLength = 0;
            };

            var lblTypeCaption = new Label { Text = "Type:", Location = new Point(12, 18), AutoSize = true };
            lblType = new Label { UseMnemonic = false, Text = ProviderVisuals.FriendlyType(provider), Location = new Point(52, 18), AutoSize = true, Font = new Font(Font, FontStyle.Bold) };

            var contentTop = 48;
            if (RequiresOAuth)
            {
                var friendly = ProviderVisuals.FriendlyType(provider);
                var bannerText = isEdit
                    ? $"{friendly} uses browser sign-in. To re-authorize, close this dialog and click \"Reconnect\" in the header."
                    : $"{friendly} uses browser sign-in. Give it a name, click \"Save & sign in\", then finish in your browser.";
                panelOAuthBanner = new Panel
                {
                    Location = new Point(12, contentTop),
                    Size = new Size(696, 56),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    BackColor = Theme.WarnTint,
                    Padding = new Padding(10)
                };
                var lblBanner = new Label
                {
                    UseMnemonic = false,
                    Text = bannerText,
                    Dock = DockStyle.Fill,
                    ForeColor = Theme.Warn,
                    TextAlign = ContentAlignment.MiddleLeft,
                    AutoEllipsis = true,
                    Font = new Font(Font, FontStyle.Bold)
                };
                panelOAuthBanner.Controls.Add(lblBanner);
                contentTop += 66;
            }

            chkShowAdvanced = new CheckBox { Text = "Show advanced options", Location = new Point(12, contentTop), AutoSize = true };
            chkShowAdvanced.CheckedChanged += (_, _) => RebuildFields();

            var fieldsTop = contentTop + 30;
            panelFields = new Panel
            {
                Location = new Point(12, fieldsTop),
                Size = new Size(696, ClientSize.Height - fieldsTop - 52),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AutoScroll = true
            };
            NativeTheme.ApplyDarkChromeIfDark(panelFields);
            // A flat combo has no edge of its own, and its fill is the dialog's: give it a hairline.
            panelFields.Paint += (_, e) =>
            {
                using var line = new Pen(Theme.BorderEmphasis);
                foreach (var combo in panelFields.Controls.OfType<ComboBox>())
                    e.Graphics.DrawRectangle(line, combo.Left - 1, combo.Top - 1, combo.Width + 1, combo.Height + 1);
            };

            var okText = RequiresOAuth && !isEdit ? "Save & sign in" : "Save";
            var okWidth = RequiresOAuth && !isEdit ? 130 : 90;
            btnOk = new GlyphButton { Text = okText, Primary = true, UseMnemonic = false, Location = new Point(ClientSize.Width - okWidth - 108, 582), Size = new Size(okWidth, 30), Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            btnOk.Click += BtnOk_Click;
            btnCancel = new GlyphButton { Text = "Cancel", Location = new Point(ClientSize.Width - 102, 582), Size = new Size(90, 30), DialogResult = DialogResult.Cancel, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            var controls = new List<Control> { lblTypeCaption, lblType, chkShowAdvanced, panelFields, btnOk, btnCancel };
            if (panelOAuthBanner is not null) controls.Insert(2, panelOAuthBanner);
            Controls.AddRange(controls.ToArray());

            DialogTheme.ApplyPanel(this);
            // A hairline parts the buttons from the fields that scroll above them.
            ResizeRedraw = true;
            Paint += (_, e) =>
            {
                using var line = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawLine(line, 0, panelFields.Bottom + 3, ClientSize.Width, panelFields.Bottom + 3);
            };

            currentSubProvider = workingValues.TryGetValue(SubProviderParamName, out var sp) ? sp : DefaultSubProvider();
            RebuildFields();
        }

        // Rclone's discriminator option is called "provider" for most backends but "vendor"
        // for webdav (and could differ again for future backends). Resolve it from the schema
        // rather than hard-coding by type — any Options[] whose sibling entries carry a
        // non-empty Provider filter tells us that option is the sub-provider driver.
        private string SubProviderParamName
        {
            get
            {
                if (string.Equals(provider.Name, "webdav", StringComparison.OrdinalIgnoreCase))
                    return "vendor";
                return "provider";
            }
        }

        private string DefaultSubProvider()
        {
            var opt = provider.Options.FirstOrDefault(o => string.Equals(o.Name, SubProviderParamName, StringComparison.Ordinal));
            return opt?.DefaultStr ?? string.Empty;
        }

        private void RebuildFields()
        {
            CaptureCurrentValues();

            panelFields.SuspendLayout();
            panelFields.Controls.Clear();
            bindings.Clear();

            var showAdvanced = chkShowAdvanced.Checked;
            var y = 10;
            const int labelX = 8;
            const int inputX = 200;
            var inputWidth = panelFields.ClientSize.Width - inputX - 24;

            // Name row lives at the top of the fields panel now so it visually belongs with
            // the other options rather than floating in the dialog header.
            var nameLabel = new Label
            {
                Text = "Name *",
                Location = new Point(labelX, y + 4),
                Size = new Size(inputX - labelX - 6, 20),
                Font = new Font(Font, FontStyle.Bold)
            };
            panelFields.Controls.Add(nameLabel);
            txtName.Location = new Point(inputX, y);
            txtName.Width = inputWidth;
            panelFields.Controls.Add(txtName);
            if (txtName.ReadOnly)
            {
                var nameReason = new Label
                {
                    UseMnemonic = false,
                    Text = nameLockedReason,
                    Location = new Point(inputX, y + 28),
                    MaximumSize = new Size(inputWidth, 0),
                    AutoSize = true,
                    ForeColor = Theme.TextSecondary,
                };
                panelFields.Controls.Add(nameReason);
                y = nameReason.Bottom + 14;
            }
            else
                y += 36;

            foreach (var opt in provider.Options)
            {
                if ((opt.Hide & 1) != 0) continue;
                if (opt.Advanced && !showAdvanced) continue;
                if (!MatchesSubProvider(opt.Provider, currentSubProvider)) continue;

                var label = new Label
                {
                    UseMnemonic = false,
                    Text = opt.Name + (opt.Required ? " *" : ""),
                    Location = new Point(labelX, y + 4),
                    Size = new Size(inputX - labelX - 6, 20),
                    TextAlign = ContentAlignment.TopLeft
                };
                if (opt.Required) label.Font = new Font(Font, FontStyle.Bold);

                var currentValue = ResolveInitialValue(opt);
                var control = CreateInput(opt, currentValue, inputX, y, inputWidth);
                bindings[opt.Name] = new FieldBinding(opt, control);
                // Bound either way, so a field that is not shown is saved exactly as a shown one.
                if (!showAdvanced && HiddenForSignIn(opt, currentValue))
                {
                    label.Dispose();
                    continue;
                }
                // The label goes in first: a screen reader names the field after the control before it.
                panelFields.Controls.Add(label);
                panelFields.Controls.Add(control);

                var helpText = opt.Help?.Trim() ?? "";
                var help = new Label
                {
                    UseMnemonic = false,
                    Text = helpText,
                    Location = new Point(inputX, y + 28),
                    Size = new Size(inputWidth, 0),
                    AutoSize = false,
                    ForeColor = Theme.TextSecondary,
                    MaximumSize = new Size(inputWidth, 0)
                };
                help.AutoSize = true;
                panelFields.Controls.Add(help);

                var rowHeight = Math.Max(help.Bottom, control.Bottom) - y;
                y += rowHeight + 14;
            }

            if (bindings.Count == 0)
            {
                panelFields.Controls.Add(new Label
                {
                    Text = "No options exposed by this provider — just save.",
                    Location = new Point(labelX, 10),
                    AutoSize = true,
                    ForeColor = Theme.TextSecondary
                });
            }

            DialogTheme.ApplyRecursive(panelFields);
            RoundedButtons.Apply(panelFields);
            panelFields.ResumeLayout();
            panelFields.PerformLayout();
        }

        // Empty by design: the sign-in does without them.
        private static readonly string[] SignInFields = { "client_id", "client_secret", "scope", "service_account_file" };

        // A new browser sign-in account needs only a name: those fields, and ones with a working
        // default, wait behind "Show advanced options". Any other empty field may be needed (zoho's
        // region, filefabric's permanent_token), so it stays.
        private bool HiddenForSignIn(RcloneProviderOption opt, string value) =>
            RequiresOAuth && !isEdit
            && !initialValues.ContainsKey(opt.Name)
            && (value.Length == 0 ? !opt.Required && SignInFields.Contains(opt.Name) : value == opt.DefaultStr);

        private string ResolveInitialValue(RcloneProviderOption opt)
        {
            if (workingValues.TryGetValue(opt.Name, out var v))
                return v;
            return opt.DefaultStr;
        }

        private Control CreateInput(RcloneProviderOption opt, string currentValue, int x, int y, int width)
        {
            var examples = opt.Examples
                .Where(ex => MatchesSubProvider(ex.Provider, currentSubProvider))
                .ToList();

            if (string.Equals(opt.Type, "bool", StringComparison.OrdinalIgnoreCase))
            {
                var cb = new CheckBox
                {
                    Location = new Point(x, y + 4),
                    Width = width,
                    Checked = string.Equals(currentValue, "true", StringComparison.OrdinalIgnoreCase),
                    Text = ""
                };
                return cb;
            }

            if (examples.Count > 0)
            {
                var combo = new ComboBox
                {
                    Location = new Point(x, y),
                    Width = width,
                    DropDownStyle = opt.Exclusive ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown
                };
                foreach (var ex in examples)
                {
                    var display = string.IsNullOrEmpty(ex.Help) ? ex.Value : $"{ex.Value}  —  {ex.Help}";
                    combo.Items.Add(new ExampleItem(ex.Value, display));
                }

                var matchIdx = -1;
                for (var i = 0; i < examples.Count; i++)
                {
                    if (string.Equals(examples[i].Value, currentValue, StringComparison.Ordinal))
                    {
                        matchIdx = i; break;
                    }
                }
                if (matchIdx >= 0) combo.SelectedIndex = matchIdx;
                else if (opt.Exclusive && examples.Count > 0) combo.SelectedIndex = 0;
                else combo.Text = currentValue;

                if (string.Equals(opt.Name, SubProviderParamName, StringComparison.Ordinal))
                {
                    combo.SelectedIndexChanged += (_, _) =>
                    {
                        currentSubProvider = ReadComboValue(combo);
                        RebuildFields();
                    };
                }
                return combo;
            }

            var tb = new TextBox
            {
                Location = new Point(x, y),
                Width = width,
                Text = opt.IsPassword && isEdit ? "" : currentValue,
                UseSystemPasswordChar = opt.IsPassword
            };
            if (opt.IsPassword && isEdit)
                tb.PlaceholderText = "(leave blank to keep existing)";
            return tb;
        }

        private static string ReadComboValue(ComboBox cb)
        {
            if (cb.SelectedItem is ExampleItem ex) return ex.Value;
            return cb.Text ?? string.Empty;
        }

        private void CaptureCurrentValues()
        {
            foreach (var (name, binding) in bindings)
            {
                var val = ReadControl(binding);
                if (val is null) continue;

                if (binding.Option.IsPassword && isEdit && val.Length == 0)
                    continue;

                workingValues[name] = val;
            }
        }

        private static string? ReadControl(FieldBinding b)
        {
            return b.Control switch
            {
                CheckBox cb => cb.Checked ? "true" : "false",
                ComboBox combo => ReadComboValue(combo),
                TextBox tb => tb.Text,
                _ => null
            };
        }

        private static bool MatchesSubProvider(string filter, string current)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            var invert = filter.StartsWith("!", StringComparison.Ordinal);
            var body = invert ? filter[1..] : filter;
            var list = body.Split(',', StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => s.Trim());
            var match = list.Contains(current, StringComparer.Ordinal);
            return invert ? !match : match;
        }

        // Why the typed name can't be saved; null when it can.
        internal string? NameError()
        {
            var name = RemoteName;
            if (name.Length == 0) return "Account name is required.";
            if (!ValidNameRegex.IsMatch(name)) return @"Account name cannot contain : \ / ? * "" < > |";
            if (takenNames.Contains(name)) return $"An account named '{name}' already exists.";
            // A locked name cannot be changed here, so it must not block saving the other options.
            return txtName.ReadOnly ? null : RcloneRemote.DriveLetterError(name);
        }

        private void BtnOk_Click(object? sender, EventArgs e)
        {
            if (NameError() is { } nameError)
            {
                MessageBox.Show(nameError, "Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var passwordFields = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (optName, binding) in bindings)
            {
                var raw = ReadControl(binding) ?? "";
                var opt = binding.Option;

                if (opt.IsPassword)
                {
                    if (raw.Length == 0)
                    {
                        if (!isEdit && opt.Required)
                        {
                            MessageBox.Show($"'{optName}' is required.", "Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            return;
                        }
                        continue;
                    }
                    passwordFields.Add(optName);
                    values[optName] = raw;
                    continue;
                }

                if (opt.Required && raw.Trim().Length == 0)
                {
                    MessageBox.Show($"'{optName}' is required.", "Validation", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                var isDefault = string.Equals(raw, opt.DefaultStr, StringComparison.Ordinal);
                var hadExisting = initialValues.ContainsKey(optName);
                if (isDefault && !hadExisting && !opt.Required)
                    continue;

                values[optName] = raw;
            }

            ResultValues = values;
            foreach (var p in passwordFields) PasswordFieldsSet.Add(p);

            // Any schema key that lived in the original config but doesn't apply to the
            // sub-provider we're saving under needs to be dropped from rclone.conf so we
            // don't leave orphaned fields from the previous flavour behind.
            if (isEdit)
            {
                foreach (var opt in provider.Options)
                {
                    if (!initialValues.ContainsKey(opt.Name)) continue;
                    if (MatchesSubProvider(opt.Provider, currentSubProvider)) continue;
                    KeysToPrune.Add(opt.Name);
                }
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        private sealed class FieldBinding
        {
            public RcloneProviderOption Option { get; }
            public Control Control { get; }
            public FieldBinding(RcloneProviderOption opt, Control c) { Option = opt; Control = c; }
        }

        private sealed class ExampleItem
        {
            public string Value { get; }
            public string Display { get; }
            public ExampleItem(string value, string display) { Value = value; Display = display; }
            public override string ToString() => Display;
        }
    }
}
