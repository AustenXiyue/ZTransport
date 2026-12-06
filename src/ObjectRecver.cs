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
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZTransport {

    [SerializationConfig(KSerialization.MemberSerialization.OptIn)]
    [AddComponentMenu("KMonoBehaviour/scripts/ObjectRecver")]
    public class ObjectRecver : KMonoBehaviour, ISaveLoadable, ISim1000ms
    {
#pragma warning disable 0649
        [MyCmpReq]
        private Storage storage;
        [MyCmpGet]
        private ZTransporter ztransporter;
        [MyCmpGet]
        private ZChannel zchannel;
        [MyCmpGet]
        private Filterable filterable;
#pragma warning restore 0649

        bool outstanding = false;
        // On a channel: whether the outstanding request is for a chunk of an
        // element (recv_packet) rather than an item (recv_object), and, with
        // the filter on Void, which kind to ask for next. That kind changes
        // after an empty answer, or after SWITCH_AFTER answers in a row, so
        // a steady flow of one kind can't starve the other.
        const int SWITCH_AFTER = 5;
        bool asked_packet = false;
        bool next_packet = true;
        int same_kind_count = 0;

        // A chunk of a solid element, or null if the element is unknown or
        // not solid. Also used by ObjectSender to put chunks back.
        public static GameObject SpawnChunk(int element_id, float mass,
                                            float temperature,
                                            byte disease_idx, int disease_count,
                                            Vector3 position) {
            Element element = ElementLoader.FindElementByHash((SimHashes) element_id);
            if (element == null || !element.IsSolid) {
                Debug.LogWarning("ZTransport: discarding a chunk of unknown element " + element_id);
                return null;
            }
            return element.substance.SpawnResource(position, mass, temperature,
                                                   disease_idx, disease_count,
                                                   true, false, false);
        }

        GameObject convert_to_gameobject(string base64) {
            byte[] compression = System.Convert.FromBase64String(base64);
            MemoryStream stream = new MemoryStream(compression);
            MemoryStream other_stream = new MemoryStream(4096); // ughhhh
            using(DeflateStream inflater = new DeflateStream(stream, CompressionMode.Decompress)) {
                inflater.CopyTo(other_stream);
            }
            byte[] object_info = other_stream.ToArray();
            // Magic voodoo
            IReader reader = new FastReader(object_info);
            Tag tag = TagManager.Create(reader.ReadKleiString());

            // Blood sacrifice -SB
            KSerialization.Manager.Clear();
            KSerialization.Manager.DeserializeDirectory(reader);

            Transform transform = this.transform;

            GameObject prefab = SaveLoader.Instance.saveManager.GetPrefab(tag);
            if (prefab == null) {
                // The sender has an item we don't (another DLC or mod).
                Debug.LogWarning("ZTransport: discarding an object of unknown type " + tag.Name);
                return null;
            }

            // Even more magic voodoo
            // The first argument gets us a blank prefab for an object defined
            //   in the base64 string, put there by the sender
            // Arugments 2-4 get the position, rotation, and localScale of the
            //   current 'this' kmonobehavior
            // Lastly is the Reader which is above
            // And finally, because its a SaveLoadRoot, that just loaded an
            //   object, we need to get that object
            SaveLoadRoot root = SaveLoadRoot.Load(prefab,
                                                  transform.GetPosition(),
                                                  transform.rotation,
                                                  transform.localScale,
                                                  reader);
            return root == null ? null : root.gameObject;
        }

        public void Sim1000ms(float dt) {
            int x, y;
            Grid.CellToXY(Grid.PosToCell(this), out x, out y);

            string channel = zchannel == null ? "" : zchannel.Channel;
            JObject message = Z.net.get_message_for(
                asked_packet ? "got_packet" : "got_object", x, y);
            if (outstanding && message != null && asked_packet) {
                outstanding = false;
                JToken packet = message["packet"];
                if (packet != null && packet.Type == JTokenType.Object) {
                    byte germ_idx = byte.MaxValue;
                    int germ_count = 0;
                    JToken germs = packet["germs"];
                    if (germs != null && germs.Type == JTokenType.Object
                        && (int) germs["id"] >= 0
                        && (int) germs["id"] < Db.Get().Diseases.Count) {
                        germ_idx = (byte) (int) germs["id"];
                        germ_count = (int) germs["count"];
                    }
                    GameObject chunk = SpawnChunk((int) packet["element"],
                                                  (float) packet["mass"],
                                                  (float) packet["temperature"],
                                                  germ_idx, germ_count,
                                                  transform.GetPosition());
                    if (chunk != null) storage.Store(chunk);
                    if (++same_kind_count >= SWITCH_AFTER) next_packet = false;
                }
                // nothing there: with the filter on Void, try items next
                else next_packet = false;
            }
            else if (outstanding && message != null) {
                outstanding = false;
                // We have a response from the server, finally ya lazy basterd
                if (message["object"] != null
                    && message["object"].Type == JTokenType.String) {

                    GameObject opaque_object = null;
                    try {
                        opaque_object = convert_to_gameobject((string)message["object"]);
                    }
                    catch (Exception e) {
                        // Corrupt or incompatible data: log it rather than
                        // throwing from the game's sim tick every time.
                        Debug.LogWarning("ZTransport: could not rebuild a received object: " + e);
                    }
                    if (opaque_object != null) {
                        storage.Store(opaque_object); // Note: We are not *adding*
                                                      // we are *storing*
                    }
                    if (++same_kind_count >= SWITCH_AFTER) next_packet = true;
                }
                // nothing there: with the filter on Void, try elements next
                else next_packet = true;
            }
            // Only send when we are enabled
            if(!outstanding && !storage.IsFull() && ztransporter.is_enabled()
               && (channel == "" || Z.net.channels_supported)) {
                // Send a message to the server asking for an object
                bool was_packet = asked_packet;
                asked_packet = false;
                message = Network.make_message("recv_object", x, y);
                if (channel != "") {
                    // The filter picks an element (a chunk of it), an item,
                    // or with Void, anything: elements and items in turn.
                    Tag wanted = filterable == null ? GameTags.Void
                        : filterable.SelectedTag;
                    bool any = !wanted.IsValid || wanted == GameTags.Void;
                    Element element = any ? null : ElementLoader.GetElement(wanted);
                    asked_packet = element != null || (any && next_packet);
                    if (asked_packet) {
                        message = Network.make_message("recv_packet", x, y);
                        message.Add("phase", "Solid");
                        if (element != null)
                            message.Add("element", (int) element.id);
                    }
                    else if (!any)
                        message.Add("tag", wanted.Name);
                    message.Add("channel", channel);
                }
                if (asked_packet != was_packet) same_kind_count = 0;
                Z.net.send_message(message);
                outstanding = true;
            }

            return;
        }

    }
}
