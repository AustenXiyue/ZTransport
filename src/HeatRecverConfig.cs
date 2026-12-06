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

using TUNING;
using UnityEngine;

namespace ZTransport {
    // Gives heat from a channel to what is around it.
    public class HeatRecverConfig : IBuildingConfig
    {
        public const string ID = "ZHeatRecver";

        public override BuildingDef CreateBuildingDef()
        {
            BuildingDef buildingDef = BuildingTemplates.CreateBuildingDef(ID, 1, 1, "zpowersender_1kw_kanim", 30, 30f, BUILDINGS.CONSTRUCTION_MASS_KG.TIER3, MATERIALS.REFINED_METALS, 1600f, BuildLocationRule.Anywhere, BUILDINGS.DECOR.PENALTY.TIER1, NOISE_POLLUTION.NONE, 0.2f);
            buildingDef.RequiresPowerInput = true;
            buildingDef.EnergyConsumptionWhenActive = 240f;
            buildingDef.PowerInputOffset = new CellOffset(0, 0);
            buildingDef.ViewMode = OverlayModes.Temperature.ID;
            buildingDef.AudioCategory = "Metal";
            buildingDef.ExhaustKilowattsWhenActive = 0f;
            buildingDef.SelfHeatKilowattsWhenActive = 0f;
            // It is meant to sit in what it heats or cools, liquid included.
            buildingDef.Floodable = false;
            buildingDef.Overheatable = false;
            buildingDef.Entombable = false;

            buildingDef.LogicInputPorts = LogicOperationalController.CreateSingleInputPortList(new CellOffset(0, 0));

            return buildingDef;
        }

        public override void ConfigureBuildingTemplate(GameObject go, Tag prefab_tag)
        {
            // Nothing registers "ChannelOnly", so the building only works on
            // a channel.
            go.AddOrGet<ZTransporter>().SetLocalAndExpectedID("HeatRecver",
                                                              "ChannelOnly");
            go.AddOrGet<ZChannel>();
            go.AddOrGet<OperationalGlueShimThing>();

            go.GetComponent<KPrefabID>().AddTag(RoomConstraints.ConstraintTags.IndustrialMachinery, false);
            go.AddOrGet<RequireInputs>();
            go.AddOrGet<EnergyConsumer>();
            go.AddOrGet<ZHeat>().deposit = false;
        }

        public override void DoPostConfigureComplete(GameObject go) {
            // Borrowed art, tinted red until it has its own.
            go.AddOrGetDef<PoweredActiveController.Def>();
            go.GetComponent<KBatchedAnimController>().TintColour = new Color32(255, 150, 130, 255);
        }
    }
}
