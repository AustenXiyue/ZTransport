/*
 * This file is part of ZTransport, copyright ©2026 AustenXiyue.
 *
 * ZTransport is free software: you can redistribute it and/or modify it under
 * the terms of the GNU General Public License as published by the Free Soft-
 * ware Foundation, either version 3 of the License, or (at your option) any
 * later version.
 *
 * ZTransport is distributed in the hope that it will be useful, but WITHOUT
 * ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FIT-
 * NESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more
 * details.
 *
 * You should have received a copy of the GNU General Public License along with
 * ZTransport. If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Linq;
using KSerialization;
using UnityEngine;
using PeterHan.PLib.UI;
using PeterHan.PLib.Core;

namespace ZTransport {
    // The named channel a gas/liquid sender or receiver uses. With a channel,
    // a sender stores into that channel on the server and a receiver takes
    // from it, whoever and wherever they are; with none (the default), the
    // building pairs by coordinates as it always has.
    [SerializationConfig(MemberSerialization.OptIn)]
    public class ZChannel : KMonoBehaviour {
        // Same limit as the server's MAX_CHANNEL.
        public const int MAX_LENGTH = 32;
        // No 0/o, 1/l/i: easy to read out to a friend.
        const string RANDOM_ALPHABET = "abcdefghjkmnpqrstuvwxyz23456789";
        static readonly System.Random random = new System.Random();

        [Serialize]
        private string channel = "";

        public string Channel { get { return channel ?? ""; } }

        #pragma warning disable 169, 649
        [MyCmpReq]
        private KSelectable selectable;
        // Gives the building the game's "Copy Settings" button.
        [MyCmpAdd]
        private CopyBuildingSettings copyBuildingSettings;
        #pragma warning restore 169, 649

        private Guid status_handle;
        private string editing;

        private static readonly Action<object, object> OnRefreshUserMenuDelegate
            = (component, data) => ((ZChannel)component).OnRefreshUserMenu();
        private static readonly Action<object, object> OnCopySettingsDelegate
            = (component, data) => ((ZChannel)component).OnCopySettings(data);

        protected override void OnPrefabInit() {
            base.OnPrefabInit();
            Subscribe((int)GameHashes.CopySettings, OnCopySettingsDelegate, this);
        }

        protected override void OnSpawn() {
            base.OnSpawn();
            Subscribe((int)GameHashes.RefreshUserMenu, OnRefreshUserMenuDelegate, this);
            UpdateStatus();
        }

        private void SetChannel(string neu) {
            channel = Clean(neu);
            UpdateStatus();
        }

        // What the server accepts: no control characters, no surrounding
        // spaces, at most MAX_LENGTH characters.
        private static string Clean(string text) {
            if (text == null) return "";
            text = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
            if (text.Length > MAX_LENGTH)
                text = text.Substring(0, MAX_LENGTH).Trim();
            return text;
        }

        public static string RandomId() {
            char[] id = new char[9];
            lock (random) {
                for (int i = 0; i < id.Length; ++i)
                    id[i] = i == 4 ? '-'
                        : RANDOM_ALPHABET[random.Next(RANDOM_ALPHABET.Length)];
            }
            return new string(id);
        }

        private void UpdateStatus() {
            status_handle = selectable.ToggleStatusItem(Z.channelStatus,
                                                        status_handle,
                                                        Channel != "", this);
        }

        private void OnCopySettings(object data) {
            ZChannel other = ((GameObject)data).GetComponent<ZChannel>();
            if (other != null) SetChannel(other.Channel);
        }

        private void OnRefreshUserMenu() {
            KIconButtonMenu.ButtonInfo info = new KIconButtonMenu.ButtonInfo(
                "action_direction_both",
                (string)STRINGS.ZTRANSPORT.CHANNEL_BUTTON,
                new System.Action(OpenDialog),
                Action.NumActions,
                null, null, null,
                (string)STRINGS.ZTRANSPORT.CHANNEL_TOOLTIP,
                true);
            Game.Instance.userMenu.AddButton(gameObject, info, 1001f);
        }

        private void OpenDialog() {
            editing = Channel;
            var dialog = new PDialog("ZTransportChannel") {
                Title = STRINGS.ZTRANSPORT.UI.CHANNEL_TITLE,
                Size = new Vector2(320f, 160f),
                DialogBackColor = PUITuning.Colors.OptionsBackground,
                DialogClosed = OnDialogClosed,
                MaxSize = new Vector2(320f, 400f),
            };
            dialog
                .AddButton("ok", STRINGS.UI.CONFIRMDIALOG.OK,
                           STRINGS.ZTRANSPORT.UI.OK_TOOLTIP,
                           PUITuning.Colors.ButtonPinkStyle)
                .AddButton("random", STRINGS.ZTRANSPORT.UI.CHANNEL_RANDOM,
                           STRINGS.ZTRANSPORT.UI.CHANNEL_RANDOM_TOOLTIP,
                           PUITuning.Colors.ButtonBlueStyle)
                .AddButton("clear", STRINGS.ZTRANSPORT.UI.CHANNEL_CLEAR,
                           STRINGS.ZTRANSPORT.UI.CHANNEL_CLEAR_TOOLTIP,
                           PUITuning.Colors.ButtonBlueStyle)
                .AddButton(PDialog.DIALOG_KEY_CLOSE,
                           STRINGS.UI.CONFIRMDIALOG.CANCEL,
                           PLibStrings.TOOLTIP_CANCEL,
                           PUITuning.Colors.ButtonBlueStyle);
            var panel = new PPanel("ChannelSettings") {
                Direction = PanelDirection.Vertical,
                Alignment = TextAnchor.UpperLeft,
                FlexSize = Vector2.right,
            };
            panel.AddChild(new PLabel("ChannelLabel") {
                    TextAlignment = TextAnchor.UpperLeft,
                    Text = STRINGS.ZTRANSPORT.UI.CHANNEL_LABEL,
                    FlexSize = Vector2.right,
                    Margin = new RectOffset(0, 10, 0, 10),
                });
            panel.AddChild(new PTextField("ChannelField") {
                    Text = Channel,
                    MaxLength = MAX_LENGTH,
                    TextStyle = PUITuning.Fonts.TextDarkStyle,
                    FlexSize = Vector2.right,
                    ToolTip = STRINGS.ZTRANSPORT.UI.CHANNEL_FIELD_TOOLTIP,
                    OnTextChanged = (widget, neu) => editing = neu,
                });
            dialog.Body.AddChild(panel);
            dialog.Build().GetComponent<KScreen>().Activate();
        }

        private void OnDialogClosed(string action) {
            switch (action) {
                case "ok": SetChannel(editing); break;
                case "random": SetChannel(RandomId()); break;
                case "clear": SetChannel(""); break;
            }
        }
    }
}
