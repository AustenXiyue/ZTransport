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
using System;
using System.IO.Compression;
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.IO;


namespace ZTransport {

    [SerializationConfig(KSerialization.MemberSerialization.OptIn)]
    [AddComponentMenu("KMonoBehaviour/scripts/ObjectSender")]
    public class ObjectSender : KMonoBehaviour, ISaveLoadable, ISim1000ms {

        [MyCmpReq]
        public Storage storage;

        #pragma warning disable 0649
        [MyCmpGet]
        private ZTransporter ztransporter;
        [MyCmpGet]
        private ZChannel zchannel;
        #pragma warning restore 0649

        // Most mass of one chunk packet: one conveyor rail's worth, as the
        // server expects.
        const float MAX_CHUNK_PACKET = 20f;

        public bool autoSend = false;

        protected override void OnSpawn()
        {
            base.OnSpawn();
        }

        protected override void OnCleanUp()
        {
            base.OnCleanUp();
        }

        bool outstanding = false;

        [Serialize]
        List<String> objects = new List<String>();
        // On a channel, chunks of plain elements go as packets (JSON), which
        // the channel merges per element, instead of as objects.
        [Serialize]
        List<String> packets = new List<String>();
        // Whether the outstanding message is from `packets`.
        bool outstanding_packet = false;

        private string channel {
            get { return zchannel == null ? "" : zchannel.Channel; }
        }

        public int get_objects_count() {
            return objects.Count + packets.Count;
        }

        // The prefab tag inside an object as queued (see add_to_object_list),
        // so a channel can hand out one kind of item on request.
        private static string object_tag(string base64) {
            using (var inflater = new DeflateStream(
                       new MemoryStream(System.Convert.FromBase64String(base64)),
                       CompressionMode.Decompress))
            using (var whole = new MemoryStream()) {
                inflater.CopyTo(whole);
                return new FastReader(whole.ToArray()).ReadKleiString();
            }
        }

        public void drop_item(GameObject go) {
            // Some weird voodoo magic is needed to drop items on the ground
            // so lets just add the object back into storage and make
            // that handle it

            storage.Store(go);
            storage.Drop(go);
        }

        public bool add_to_object_list() {
            GameObject suitableObject
                = this.PopObject();

            // No suitable objects to send, so we didnt add anything
            if (suitableObject == null) return false;

            if (channel != "" && suitableObject.GetComponent<ElementChunk>() != null) {
                PrimaryElement element = suitableObject.GetComponent<PrimaryElement>();
                float mass_left = element.Mass;
                int germs_left = element.DiseaseIdx == byte.MaxValue ? 0
                    : element.DiseaseCount;
                while (mass_left > 0f) {
                    float mass = Math.Min(mass_left, MAX_CHUNK_PACKET);
                    int germs = mass >= mass_left ? germs_left
                        : (int) (germs_left * (mass / mass_left));
                    JObject packet = new JObject {
                        { "element", (int) element.ElementID },
                        { "mass", mass },
                        { "temperature", element.Temperature },
                    };
                    if (germs > 0)
                        packet.Add("germs", new JObject {
                                { "id", (int) element.DiseaseIdx },
                                { "count", germs } });
                    packets.Add(packet.ToString(Formatting.None));
                    mass_left -= mass;
                    germs_left -= germs;
                }
                Util.KDestroyGameObject(suitableObject);
                return true;
            }

            KSerialization.Manager.Clear();

            MemoryStream stream = new MemoryStream(Z.max_message_size);
            BinaryWriter writer = new BinaryWriter(stream);

            suitableObject.AddOrGet<SaveLoadRoot>().SaveWithoutTransform(writer);

            byte[] serialized_object = stream.ToArray();
            // oh boy... -SB
            stream = new MemoryStream(Z.max_message_size);
            using(DeflateStream deflated = new DeflateStream(stream, CompressionMode.Compress)) {
                writer = new BinaryWriter(deflated);
                string name = suitableObject.GetComponent<KPrefabID>().GetSaveLoadTag().Name;
                writer.WriteKleiString(name);
                // AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA -SB
                KSerialization.Manager.SerializeDirectory(writer);
                writer.Write(serialized_object);
                // IS THIS ENOUGH? WHAT MORE DO YOU WANT, O GREAT AND CAP-
                // RICIOUS GODS OF SERIALIZATION MAGIC?! -SB
            }

            var message = stream.ToArray();
            if (message.Length > Z.max_message_size) {
                Debug.Log("Object Buffered exceded the max bytes so, I THREW IT ON THE GROUND");
                drop_item(suitableObject);
            } else {
                objects.Add(System.Convert.ToBase64String(message));
                Util.KDestroyGameObject(suitableObject);
            }

            return true;
        }

        public void Sim1000ms(float dt) {
            int x, y;
            Grid.CellToXY(Grid.PosToCell(this), out x, out y);

            string channel = this.channel;
            // Chunk packets only go to channels; once off a channel, put them
            // back as chunks, to go on as objects.
            if (channel == "" && packets.Count > 0 && !outstanding) {
                foreach (string json in packets) {
                    JObject packet = JObject.Parse(json);
                    JToken germs = packet["germs"];
                    GameObject chunk = ObjectRecver.SpawnChunk(
                        (int) packet["element"], (float) packet["mass"],
                        (float) packet["temperature"],
                        germs == null ? byte.MaxValue : (byte) (int) germs["id"],
                        germs == null ? 0 : (int) germs["count"],
                        transform.GetPosition());
                    if (chunk != null) storage.Store(chunk);
                }
                packets.Clear();
            }

            // Buffer five objects to send, that way you dont only get
            // 20g (or whatever) per second
            if (autoSend && (objects.Count + packets.Count <= 5)) add_to_object_list();

            JObject message = Z.net.get_message_for(
                outstanding_packet ? "sent_packet" : "sent_object", x, y);
            if(outstanding && message != null) {
                // We got a response from the server, deal with it
                if ((bool) message["accepted"]) {
                    if (outstanding_packet) packets.RemoveAt(0);
                    else objects.RemoveAt(0);
                }
                outstanding = false;
            }
            // Only send message when enabled, you know the rest. A channel
            // takes whatever we send, so it needs no linked receiver.
            bool ready = channel != ""
                ? ztransporter.is_enabled() && Z.net.channels_supported
                : ztransporter.is_enabled_and_linked();
            if(!outstanding && ready && (objects.Count != 0
                                         || (channel != "" && packets.Count != 0))) {
                // We are not currently waiting for a message
                // so make a message, and then wait for response
                outstanding_packet = channel != "" && packets.Count != 0;
                if (outstanding_packet) {
                    message = Network.make_message("send_packet", x, y);
                    message["phase"] = "Solid";
                    message["packet"] = JObject.Parse(packets[0]);
                } else {
                    message = Network.make_message("send_object", x, y);
                    String object_to_send = objects[0];
                    message["object"] = object_to_send;
                    if (channel != "") message["tag"] = object_tag(object_to_send);
                }
                if (channel != "") message["channel"] = channel;
                // We need to (re)send the current message to the server
                Z.net.send_message(message);
                outstanding = true;
            }
        }

        private GameObject PopObject()
        {
            List<GameObject> items = this.storage.items;

            if (items.Count == 0) return null;

            GameObject item = items[0];
            storage.Remove(item, false);
            return item;
        }
    }
}
