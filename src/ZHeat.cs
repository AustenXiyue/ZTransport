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
using KSerialization;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ZTransport {
    // A heat sender (deposit) takes heat from the cells around it, down to its
    // target temperature, and stores it in its channel; a heat receiver takes
    // heat from its channel and gives it to the cells around it, up to its
    // target temperature. Heat only travels through channels, and a channel
    // gives out no more heat than was put in.
    //
    // The heat moved but not yet passed on (to the server, or to the cells)
    // waits in `buffer`, so none is lost while the server is away: a sender
    // stops cooling when its buffer is full, a receiver stops heating when its
    // buffer is empty.
    [SerializationConfig(MemberSerialization.OptIn)]
    public class ZHeat : KMonoBehaviour, ISim200ms, ISim1000ms, ISingleSliderControl {
        // Most heat one building moves, in kDTU per second.
        public const float MAX_KDTU_PER_S = 100f;
        const float BUFFER_KDTU = MAX_KDTU_PER_S * 2f;
        // Cells this far from the building, in either direction, are reached.
        const int RADIUS = 1;
        const float MIN_TARGET_C = -100f;
        const float MAX_TARGET_C = 200f;
        public const string SLIDER_TITLE_KEY = "STRINGS.UI.UISIDESCREENS.ZHEATSIDESCREEN.TITLE";
        public const string SLIDER_TOOLTIP_KEY = "STRINGS.UI.UISIDESCREENS.ZHEATSIDESCREEN.TOOLTIP";

        // Set by the building config: true for a sender, false for a receiver.
        public bool deposit;

        [Serialize]
        private float target_temperature = 293.15f; // K
        [Serialize]
        private float buffer = 0f; // kDTU

        #pragma warning disable 649
        [MyCmpReq]
        private Operational operational;
        [MyCmpReq]
        private ZTransporter ztransporter;
        [MyCmpReq]
        private ZChannel zchannel;
        #pragma warning restore 649

        private bool outstanding = false;
        private float outstanding_kdtu = 0f;
        private readonly int[] cells = new int[(2 * RADIUS + 1) * (2 * RADIUS + 1)];
        private readonly float[] needs = new float[(2 * RADIUS + 1) * (2 * RADIUS + 1)];

        // Moves heat between the cells and the buffer.
        public void Sim200ms(float dt) {
            float budget = Math.Min(MAX_KDTU_PER_S * dt,
                                    deposit ? BUFFER_KDTU - buffer : buffer);
            float moved = 0f;
            if (operational.IsOperational && budget > 0f) {
                int origin = Grid.PosToCell(this);
                int world = Grid.WorldIdx[origin];
                int count = 0;
                float total = 0f;
                for (int dy = -RADIUS; dy <= RADIUS; ++dy) {
                    for (int dx = -RADIUS; dx <= RADIUS; ++dx) {
                        if (!Grid.IsCellOffsetValid(origin, dx, dy)) continue;
                        int cell = Grid.OffsetCell(origin, dx, dy);
                        if (!Grid.IsValidCellInWorld(cell, world)
                            || Grid.Mass[cell] <= 0f) continue;
                        // kDTU to bring the cell to the target temperature
                        float need = (deposit
                                      ? Grid.Temperature[cell] - target_temperature
                                      : target_temperature - Grid.Temperature[cell])
                            * Grid.Element[cell].specificHeatCapacity * Grid.Mass[cell];
                        if (need <= 0f) continue;
                        cells[count] = cell;
                        needs[count++] = need;
                        total += need;
                    }
                }
                moved = Math.Min(budget, total);
                for (int i = 0; i < count && moved > 0f; ++i) {
                    float kdtu = moved * needs[i] / total;
                    SimMessages.ModifyEnergy(cells[i], deposit ? -kdtu : kdtu,
                                             deposit ? 10000f : target_temperature,
                                             SimMessages.EnergySourceID.StructureTemperature);
                }
                buffer += deposit ? moved : -moved;
            }
            operational.SetActive(moved > 0f);
        }

        // Passes the buffer on to the channel, or fills it from the channel.
        public void Sim1000ms(float dt) {
            int x, y;
            Grid.CellToXY(Grid.PosToCell(this), out x, out y);
            if (outstanding) {
                JObject reply = Z.net.get_message_for(deposit ? "sent_heat" : "got_heat",
                                                      x, y);
                if (reply != null) {
                    outstanding = false;
                    if (deposit) {
                        if ((bool)reply["accepted"])
                            buffer = Math.Max(0f, buffer - outstanding_kdtu);
                    }
                    else buffer += Math.Max(0f, (float)reply["kdtu"]);
                }
            }
            string channel = zchannel.Channel;
            if (outstanding || channel == "" || !Z.net.channels_supported
                || !ztransporter.is_enabled()) return;
            JObject message;
            if (deposit) {
                if (buffer <= 0f) return;
                message = Network.make_message("send_heat", x, y);
                message["kdtu"] = outstanding_kdtu = buffer;
            }
            else {
                if (buffer >= BUFFER_KDTU) return;
                message = Network.make_message("recv_heat", x, y);
                message["max_kdtu"] = BUFFER_KDTU - buffer;
            }
            message["channel"] = channel;
            Z.net.send_message(message);
            outstanding = true;
        }

        // The target temperature slider, in °C.
        public string SliderTitleKey => SLIDER_TITLE_KEY;
        public string SliderUnits => STRINGS.UI.UNITSUFFIXES.TEMPERATURE.CELSIUS;
        public int SliderDecimalPlaces(int index) => 0;
        public float GetSliderMin(int index) => MIN_TARGET_C;
        public float GetSliderMax(int index) => MAX_TARGET_C;
        public float GetSliderValue(int index) => target_temperature - 273.15f;
        public void SetSliderValue(float value, int index) {
            target_temperature = Mathf.Clamp(value, MIN_TARGET_C, MAX_TARGET_C) + 273.15f;
        }
        public string GetSliderTooltipKey(int index) => SLIDER_TOOLTIP_KEY;
        public string GetSliderTooltip(int index) {
            return string.Format(Strings.Get(SLIDER_TOOLTIP_KEY),
                                 GameUtil.GetFormattedTemperature(target_temperature),
                                 GameUtil.GetFormattedHeatEnergy(buffer * 1000f));
        }
    }
}
