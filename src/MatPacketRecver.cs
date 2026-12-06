/*
 * This file is part of ZTransport, copyright ©2020 BloodyRum.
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

using KSerialization;
using System; // Needed for math
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZTransport {
    
    [SerializationConfig(KSerialization.MemberSerialization.OptIn)]
    [AddComponentMenu("KMonoBehaviour/scripts/MatPacketRecver")]
    public class MatPacketRecver : KMonoBehaviour, ISaveLoadable
    {
        private static readonly Operational.Flag outputConduitFlag = new Operational.Flag("output_conduit", Operational.Flag.Type.Functional);
        private int utilityCell = -1;
        [SerializeField]
        public ConduitType conduitType;
        [SerializeField]
        public SimHashes[] elementFilter;
        [SerializeField]
        public bool invertElementFilter;
        [SerializeField]
        public bool blocked;

#pragma warning disable 0649
        [MyCmpReq]
        private Operational operational;
        [MyCmpReq]
        private ZTransporter ztransporter;
        [MyCmpGet]
        private ZChannel zchannel;
        [MyCmpGet]
        private Filterable filterable;
#pragma warning restore 0649

        private HandleVector<int>.Handle partitionerEntry;

        public ConduitType TypeOfConduit
        {
            get
            {
                return this.conduitType;
            }
        }

        public ConduitFlow.ConduitContents ConduitContents
        {
            get
            {
                return this.GetConduitManager().GetContents(this.utilityCell);
            }
        }

        public void SetConduitType(ConduitType type)
        {
            this.conduitType = type;
        }

        public ConduitFlow GetConduitManager()
        {
            switch (this.conduitType)
            {
                case ConduitType.Gas:
                    return Game.Instance.gasConduitFlow;
                case ConduitType.Liquid:
                    return Game.Instance.liquidConduitFlow;
                default:
                    return (ConduitFlow) null;
            }
        }

        private void OnConduitConnectionChanged(object data)
        {
            this.Trigger(-2094018600, (object) this.IsConnected);
        }

        // The packet we got from the server but have not yet managed to push
        // into the pipe. It is saved with the game, so a full pipe or a save
        // and reload never destroys it.
        [Serialize]
        private int pending_element;
        [Serialize]
        private float pending_mass = 0f;
        [Serialize]
        private float pending_temperature;
        [Serialize]
        private byte pending_disease_idx = byte.MaxValue;
        [Serialize]
        private int pending_disease_count;

        protected override void OnSpawn()
        {
            base.OnSpawn();
            GameScheduler.Instance.Schedule("PlumbingTutorial", 2f, (System.Action<object>) (obj => Tutorial.Instance.TutorialMessage(Tutorial.TutorialMessages.TM_Plumbing, true)), (object) null, (SchedulerGroup) null);
            this.utilityCell = this.GetComponent<Building>().GetUtilityOutputCell();
            this.partitionerEntry = GameScenePartitioner.Instance.Add("ConduitConsumer.OnSpawn", (object) this.gameObject, this.utilityCell, GameScenePartitioner.Instance.objectLayers[this.conduitType == ConduitType.Gas ? 12 : 16], new System.Action<object>(this.OnConduitConnectionChanged));
            this.GetConduitManager().AddConduitUpdater(new System.Action<float>(this.ConduitUpdate), ConduitFlowPriority.Dispense);
            this.OnConduitConnectionChanged((object) null);
        }

        protected override void OnCleanUp()
        {
            this.GetConduitManager().RemoveConduitUpdater(new System.Action<float>(this.ConduitUpdate));
            GameScenePartitioner.Instance.Free(ref this.partitionerEntry);
            base.OnCleanUp();
        }

        private void ConduitUpdate(float dt)
        {
            this.operational.SetFlag(MatPacketRecver.outputConduitFlag, this.IsConnected);
            this.blocked = false;
            this.Dispense(dt);
        }

        private void Dispense(float dt)
        {
            this.ReceivePacket();
            if (pending_mass <= 0f)
                return;
            float added = this.GetConduitManager().AddElement(this.utilityCell, (SimHashes) pending_element, pending_mass, pending_temperature, pending_disease_idx, pending_disease_count);
            if (added > 0f)
            {
                // AddElement moved germs in proportion to the mass it took
                // (same formula); take the same number out of what we hold.
                pending_disease_count -= (int) (added / pending_mass * pending_disease_count);
                pending_mass -= added;
                if (pending_mass <= 0f) {
                    pending_mass = 0f;
                    pending_disease_idx = byte.MaxValue;
                    pending_disease_count = 0;
                }
            }
            else
                this.blocked = true;
        }

        bool outstanding = false;

        // Takes the server's answer, if one came, into the pending packet, and
        // asks for the next packet only once the pending one is all in the
        // pipe.
        private void ReceivePacket() {
            // Maybe make it buffer an extra message, that might help?

            // better version: grab stuff from our ass, I mean network - BR

            int x, y;
            Grid.CellToXY(Grid.PosToCell(this), out x, out y);

            JObject message = Z.net.get_message_for("got_packet", x, y);
            if (outstanding && message != null) {
                outstanding = false;
                // We have a response from the server, finally ya lazy basterd
                if (message["packet"] != null
                    && message["packet"].Type == JTokenType.Object) {
                    JObject mat_packet = (JObject) message["packet"];
                    SimHashes element = (SimHashes) (int) mat_packet["element"];
                    if (ElementLoader.FindElementByHash(element) == null) {
                        // The sender has an element we don't (another DLC or
                        // mod). Losing the packet beats crashing the game.
                        Debug.LogWarning("ZTransport: discarding a packet of unknown element " + (int) element);
                    }
                    else {
                        pending_element = (int) element;
                        pending_mass = (float) mat_packet["mass"];
                        pending_temperature = (float) mat_packet["temperature"];
                        pending_disease_idx = byte.MaxValue;
                        pending_disease_count = 0;
                        JToken germ_packet = mat_packet["germs"];
                        if (germ_packet != null
                            && germ_packet.Type == JTokenType.Object) {
                            int germ_id = (int) germ_packet["id"];
                            // Unknown germs (another DLC or mod) are dropped.
                            if (germ_id >= 0 && germ_id < Db.Get().Diseases.Count) {
                                pending_disease_idx = (byte) germ_id;
                                pending_disease_count = (int) germ_packet["count"];
                            }
                        }
                    }
                }
            }
            string channel = zchannel == null ? "" : zchannel.Channel;
            // Only ask for goodies when we are enabled and have room for them
            if (!outstanding && pending_mass <= 0f
                && ztransporter.is_enabled()
                && (channel == "" || Z.net.channels_supported)) {
                // Send a message to the server asking for goodies

                message = Network.make_message("recv_packet", x, y);
                message.Add("phase", this.conduitType == ConduitType.Liquid ?
                            "Liquid" : "Gas");
                if (channel != "") {
                    message.Add("channel", channel);
                    // Void in the filter means "anything"
                    Tag wanted = filterable == null ? GameTags.Void
                        : filterable.SelectedTag;
                    Element element = wanted.IsValid && wanted != GameTags.Void
                        ? ElementLoader.GetElement(wanted) : null;
                    if (element != null)
                        message.Add("element", (int) element.id);
                }
                Z.net.send_message(message);
                outstanding = true;
            }
        }

        public bool IsConnected
        {
            get
            {
                GameObject gameObject = Grid.Objects[this.utilityCell, this.conduitType == ConduitType.Gas ? 12 : 16];
                return gameObject != null
                    && gameObject.GetComponent<BuildingComplete>() != null;
            }
        }
    }
}
