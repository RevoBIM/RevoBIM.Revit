using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// IFC classes chosen by family name. A category such as Duct Accessories or Mechanical Equipment holds many kinds of thing, so
    /// IfcClasses can only give it the likeliest class; a rule here ("attenuator, silencer" to IfcDuctSilencer) gives the right one.
    ///
    /// The exporter has no option for this, but it does read "Export Type to IFC As" on a family type. So for the length of one export
    /// that parameter is filled in on the types a rule matches, inside the export's own transaction, which is rolled back afterwards.
    /// A type somebody has already given a class is never touched, and a class on an element itself still wins.
    /// </summary>
    public static class IfcFamilyRules
    {
        /// <summary>"" is the built-in list, so a setup saved today gets tomorrow's improvements to it. Off is no rules at all.</summary>
        public const string Key = "ifc.family_rules";
        public const string Off = "off";

        public sealed class FamilyRule
        {
            /// <summary>Comma separated words or phrases. Any one of them is enough.</summary>
            public readonly string Words;
            /// <summary>IFC 4 class, with a predefined type after a dot where there is one: IfcDamper.FIREDAMPER.</summary>
            public readonly string Class;
            private readonly List<string> phrases;

            public FamilyRule(string words, string ifcClass)
            {
                Words = string.Join(", ", (words ?? "").Split(',').Select(Clean).Where(w => w.Length > 0));
                Class = Clean(ifcClass);
                phrases = Words.Split(',').Select(w => Normal(w, false)).Where(w => w.Trim().Length > 0).ToList();
            }

            public bool Usable { get { return phrases.Count > 0 && Class.Length > 0; } }

            /// <summary>keys from Keys(). Whole words, and the last may be a plural.</summary>
            internal bool Matches(string[] keys)
            {
                foreach (string phrase in phrases)
                {
                    string stem = phrase.Substring(0, phrase.Length - 1); // without the closing space
                    foreach (string key in keys)
                        if (key.Contains(phrase) || key.Contains(stem + "s ") || key.Contains(stem + "es ")) return true;
                }
                return false;
            }
        }

        // The separators of the stored form can be in neither part.
        private static string Clean(string text)
        {
            return new string((text ?? "").Select(ch => ch == ';' || ch == '|' || char.IsControl(ch) ? ' ' : ch).ToArray()).Trim();
        }

        // First match wins, so the particular comes before the general: a fused spur named after the fan coil it feeds is a spur,
        // and a fan coil unit is not a fan.
        private const string BuiltInText =
            // electrical points, often named after what they serve
            "fused connection unit, fused spur, switched spur, unswitched spur | IfcOutlet.POWEROUTLET;" +
            "alarm interface unit, interface module | IfcController;" +
            "call point, break glass, manual pull station | IfcAlarm.BREAKGLASSBUTTON;" +
            "fire panel, fire alarm panel, fire alarm repeater, alarm panel | IfcUnitaryControlElement.ALARMPANEL;" +
            "control panel, mechanical control panel, MCP | IfcUnitaryControlElement.CONTROLPANEL;" +
            "heat detector | IfcSensor.HEATSENSOR;" +
            "smoke detector, aspirating detector | IfcSensor.SMOKESENSOR;" +
            "multi detector, multi sensor detector, flame detector | IfcSensor.FIRESENSOR;" +
            "presence detector, motion sensor, occupancy sensor, PIR | IfcSensor.MOVEMENTSENSOR;" +
            "sounder, siren, alarm bell | IfcAlarm.SIREN;" +
            "beacon, VAD, warning lamp | IfcAlarm.LIGHT;" +
            "pull cord | IfcAlarm.MANUALPULLBOX;" +
            "alarm reset | IfcAlarm;" +
            "thermostat | IfcUnitaryControlElement.THERMOSTAT;" +
            "temperature sensor | IfcSensor.TEMPERATURESENSOR;" +
            "CO2 sensor | IfcSensor.CO2SENSOR;" +
            "sensor, flow switch, pressure switch, gas detector, leak detector | IfcSensor;" +
            "controller, lighting control device, lighting control module | IfcController;" +
            "actuator, door auto swing | IfcActuator;" +
            "network switch, router, wifi, wireless access point, data cabinet, comms cabinet | IfcCommunicationsAppliance.NETWORKAPPLIANCE;" +
            "intercom, telephone, EVC, refuge | IfcCommunicationsAppliance;" +
            "camera, CCTV | IfcAudioVisualAppliance.CAMERA;" +
            "loudspeaker, speaker | IfcAudioVisualAppliance.SPEAKER;" +
            "projector | IfcAudioVisualAppliance.PROJECTOR;" +
            "television, TV screen | IfcAudioVisualAppliance.DISPLAY;" +
            "data outlet, data point, data socket, RJ45 | IfcOutlet.DATAOUTLET;" +
            "media plate, TV outlet, aerial outlet | IfcOutlet.AUDIOVISUALOUTLET;" +
            "socket, power outlet, flex outlet, cooker outlet, floor box, EV charging, EV charger | IfcOutlet.POWEROUTLET;" +
            "transfer switch, ATS, changeover switch | IfcSwitchingDevice;" +
            "isolator, switch disconnector | IfcSwitchingDevice.SWITCHDISCONNECTOR;" +
            "emergency stop, knock off button | IfcSwitchingDevice.EMERGENCYSTOP;" +
            "dimmer | IfcSwitchingDevice.DIMMERSWITCH;" +
            "main switch board, main switchboard, switchboard, switch board, switchgear, MSB | IfcElectricDistributionBoard.SWITCHBOARD;" +
            "consumer unit | IfcElectricDistributionBoard.CONSUMERUNIT;" +
            "distribution board, panelboard, panel board, MCCB panel | IfcElectricDistributionBoard.DISTRIBUTIONBOARD;" +
            "switch | IfcSwitchingDevice.TOGGLESWITCH;" +
            "busbar | IfcCableSegment.BUSBARSEGMENT;" +
            "junction box, adaptable box | IfcJunctionBox;" +
            "hand dryer, hand drier | IfcElectricAppliance.HANDDRYER;" +
            "water meter | IfcFlowMeter.WATERMETER;" +
            "gas meter | IfcFlowMeter.GASMETER;" +
            "meter | IfcFlowMeter.ENERGYMETER;" +
            "PV panel, photovoltaic, solar panel | IfcSolarDevice.SOLARPANEL;" +
            "solar thermal, solar collector | IfcSolarDevice.SOLARCOLLECTOR;" +
            "UPS, battery storage | IfcElectricFlowStorageDevice;" +
            "generator | IfcElectricGenerator;" +
            "transformer | IfcTransformer;" +
            // openings and supports
            "BWIC, builders work, penetration, provision for void | IfcBuildingElementProxy.PROVISIONFORVOID;" +
            "support, hanger, anchor, bigfoot, big foot, pipe clip | IfcDiscreteAccessory;" +
            // duct accessories
            "VAV, variable air volume, air terminal box | IfcAirTerminalBox;" +
            "CAV, constant air volume | IfcAirTerminalBox.CONSTANTFLOW;" +
            "attenuator, silencer, cross talk, CTA | IfcDuctSilencer;" +
            "fire and smoke damper, fire smoke damper, smoke and fire damper, FSD, MSFD, MFSD | IfcDamper.FIRESMOKEDAMPER;" +
            "smoke damper, smoke control damper | IfcDamper.SMOKEDAMPER;" +
            "fire damper | IfcDamper.FIREDAMPER;" +
            "volume control damper, balancing damper, VCD | IfcDamper.BALANCINGDAMPER;" +
            "non return damper, backdraught damper, backdraft damper, NRD | IfcDamper.BACKDRAFTDAMPER;" +
            "motorised damper, motorized damper, control damper, motorised | IfcDamper.CONTROLDAMPER;" +
            "damper | IfcDamper;" +
            "access door | IfcDuctFitting;" +
            // plant
            "fan coil, fan coil unit, FCU | IfcUnitaryEquipment;" +
            "air handling unit, air handler, AHU | IfcUnitaryEquipment.AIRHANDLER;" +
            "heat recovery, MVHR, HRU, HRV, ERV, mrxbox, lossnay, sentinel kinetic | IfcAirToAirHeatRecovery;" +
            "outdoor unit, condenser, condensor, condensing unit | IfcCondenser;" +
            "cassette, split system, indoor unit, AC unit, ACU, AC floor, air conditioning, high wall unit, VRF, VRV | " +
                "IfcUnitaryEquipment.AIRCONDITIONINGUNIT;" +
            "dehumidifier | IfcUnitaryEquipment.DEHUMIDIFIER;" +
            "heat pump, ASHP, GSHP, WSHP | IfcUnitaryEquipment;" +
            "storage tank, water tank, break tank, buffer tank, header tank, buffer vessel, pressure vessel, hot water cylinder, " +
                "HWS cylinder, DHW cylinder, calorifier, thermal store | IfcTank.STORAGE;" +
            "expansion vessel, expansion tank | IfcTank.EXPANSION;" +
            "heat exchanger, heat interface unit, HIU | IfcHeatExchanger;" +
            "pump, booster set, pressurisation unit, pressurization unit, magna3 | IfcPump;" +
            "chiller | IfcChiller;" +
            "cooling tower, dry cooler | IfcCoolingTower;" +
            "boiler, water heater | IfcBoiler.WATER;" +
            "coil, heater battery, reheat battery, duct heater | IfcCoil;" +
            "radiator, towel rail, convector, trench heating, radiant panel, panel heater, unit heater, electric heater | IfcSpaceHeater;" +
            "compressor | IfcCompressor;" +
            "humidifier | IfcHumidifier;" +
            "fan | IfcFan;" +
            "strainer | IfcFilter.STRAINER;" +
            "water softener, water conditioner, water treatment, RO unit, filter, filtration, separator, seperator, sepparator, UV disinfectant, " +
                "UV steriliser | IfcFilter;" +
            // pipework and drainage
            "dry riser, wet riser, landing valve, hose reel, hydrant, sprinkler | IfcFireSuppressionTerminal;" +
            "floor drain, trench drain, gully, gulley, waste connection, rainwater outlet | IfcWasteTerminal;" +
            "interceptor, grease trap | IfcInterceptor;" +
            "gauge, pressure gauge | IfcFlowInstrument;" +
            "non return valve, NRV, check valve | IfcValve.CHECK;" +
            "pressure reducing valve, PRV | IfcValve.PRESSUREREDUCING;" +
            "pressure relief valve, safety valve | IfcValve.PRESSURERELIEF;" +
            "double regulating valve, DRV | IfcValve.DOUBLEREGULATING;" +
            "commissioning set, commissioning valve | IfcValve.COMMISSIONING;" +
            "balancing valve, regulating valve, DPCV, PICV | IfcValve.REGULATING;" +
            "mixing valve, TMV | IfcValve.MIXING;" +
            "air admittance valve, AAV | IfcValve.ANTIVACUUM;" +
            "air release valve, automatic air vent | IfcValve.AIRRELEASE;" +
            "isolating valve, isolation valve, ball valve, gate valve, butterfly valve, lever valve | IfcValve.ISOLATING;" +
            "bib tap | IfcValve.FAUCET;" +
            "valve | IfcValve;" +
            "tundish | IfcPipeFitting";

        public static readonly List<FamilyRule> BuiltIn = Parse(BuiltInText);

        /// <summary>
        /// The categories a rule may act on. Walls, doors and furniture are never renamed by a word in their name, and air terminals,
        /// light fittings and sprinklers are left out because their category already gives the right class.
        /// </summary>
        public static readonly Dictionary<long, string> Categories = new Dictionary<long, string>
        {
            { -2001040, "Electrical Equipment" }, { -2001060, "Electrical Fixtures" }, { -2008087, "Lighting Devices" },
            { -2008081, "Communication Devices" }, { -2008079, "Security Devices" }, { -2008083, "Data Devices" },
            { -2008085, "Fire Alarm Devices" }, { -2008077, "Nurse Call Devices" }, { -2008075, "Telephone Devices" },
            { -2008232, "Mechanical Control Devices" }, { -2001140, "Mechanical Equipment" }, { -2008016, "Duct Accessories" },
            { -2008055, "Pipe Accessories" }, { -2008234, "Plumbing Equipment" }, { -2001160, "Plumbing Fixtures" },
            { -2000151, "Generic Models" }, { -2001350, "Specialty Equipment" },
        };

        // ============================================================
        // the stored form
        // ============================================================

        /// <summary>"words | class; words | class". An entry that is not both is dropped.</summary>
        public static List<FamilyRule> Parse(string text)
        {
            var rules = new List<FamilyRule>();
            foreach (string entry in (text ?? "").Split(';'))
            {
                int bar = entry.IndexOf('|');
                if (bar < 0) continue;
                var rule = new FamilyRule(entry.Substring(0, bar), entry.Substring(bar + 1));
                if (rule.Usable) rules.Add(rule);
            }
            return rules;
        }

        /// <summary>What to keep for a list: "" for the built-in one, Off for an empty one.</summary>
        public static string Format(IEnumerable<FamilyRule> rules)
        {
            string text = Join(rules);
            return text.Length == 0 ? Off : text == Join(BuiltIn) ? "" : text;
        }

        private static string Join(IEnumerable<FamilyRule> rules)
        {
            return string.Join("; ", rules.Where(r => r.Usable).Select(r => r.Words + " | " + r.Class));
        }

        /// <summary>The rules a stored value stands for.</summary>
        public static List<FamilyRule> Read(string stored)
        {
            stored = (stored ?? "").Trim();
            if (stored.Length == 0) return BuiltIn;
            return stored.Equals(Off, StringComparison.OrdinalIgnoreCase) ? new List<FamilyRule>() : Parse(stored);
        }

        // ============================================================
        // matching
        // ============================================================

        /// <summary>" lower case words ", any punctuation a space. split also parts words run together: FireDamper, HVACDampers.</summary>
        internal static string Normal(string text, bool split)
        {
            var output = new StringBuilder(" ");
            text = (text ?? "").Replace("&", " and ");
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (!char.IsLetterOrDigit(ch))
                {
                    if (output[output.Length - 1] != ' ') output.Append(' ');
                    continue;
                }
                if (split && i > 0 && char.IsUpper(ch) && output[output.Length - 1] != ' ' &&
                    (char.IsLower(text[i - 1]) || (char.IsUpper(text[i - 1]) && i + 1 < text.Length && char.IsLower(text[i + 1]))))
                    output.Append(' ');
                output.Append(char.ToLowerInvariant(ch));
            }
            if (output[output.Length - 1] != ' ') output.Append(' ');
            return output.ToString();
        }

        /// <summary>A name as it is written and with its run-together words parted, for FamilyRule.Matches.</summary>
        public static string[] Keys(string name) { return new[] { Normal(name, false), Normal(name, true) }; }

        /// <summary>The first rule that fits "Family: Type", or null.</summary>
        public static FamilyRule Find(IEnumerable<FamilyRule> rules, string name)
        {
            string[] keys = Keys(name);
            return rules.FirstOrDefault(r => r.Matches(keys));
        }

        // ============================================================
        // classes
        // ============================================================

        /// <summary>What the editor offers.</summary>
        public static readonly List<(string Label, string Class)> Choices = BuildChoices();

        private static List<(string, string)> BuildChoices()
        {
            var names = new (string, string)[]
            {
                ("Actuator", "IfcActuator"), ("Air handling unit", "IfcUnitaryEquipment.AIRHANDLER"), ("Air terminal", "IfcAirTerminal"),
                ("Air conditioning unit", "IfcUnitaryEquipment.AIRCONDITIONINGUNIT"), ("Alarm", "IfcAlarm"),
                ("Alarm, beacon", "IfcAlarm.LIGHT"), ("Alarm, call point", "IfcAlarm.BREAKGLASSBUTTON"), ("Alarm, pull cord", "IfcAlarm.MANUALPULLBOX"), ("Alarm, sounder", "IfcAlarm.SIREN"),
                ("Alarm panel", "IfcUnitaryControlElement.ALARMPANEL"), ("Attenuator", "IfcDuctSilencer"),
                ("Audio visual", "IfcAudioVisualAppliance"), ("Audio visual, camera", "IfcAudioVisualAppliance.CAMERA"),
                ("Audio visual, display", "IfcAudioVisualAppliance.DISPLAY"), ("Audio visual, projector", "IfcAudioVisualAppliance.PROJECTOR"),
                ("Audio visual, speaker", "IfcAudioVisualAppliance.SPEAKER"), ("Boiler or water heater", "IfcBoiler.WATER"),
                ("Builder's work opening", "IfcBuildingElementProxy.PROVISIONFORVOID"), ("Busbar", "IfcCableSegment.BUSBARSEGMENT"),
                ("Chiller", "IfcChiller"), ("Coil", "IfcCoil"), ("Communications", "IfcCommunicationsAppliance"),
                ("Communications, network", "IfcCommunicationsAppliance.NETWORKAPPLIANCE"), ("Compressor", "IfcCompressor"),
                ("Condenser", "IfcCondenser"), ("Control panel", "IfcUnitaryControlElement.CONTROLPANEL"), ("Controller", "IfcController"),
                ("Cooling tower", "IfcCoolingTower"), ("Damper", "IfcDamper"), ("Damper, control", "IfcDamper.CONTROLDAMPER"),
                ("Damper, fire", "IfcDamper.FIREDAMPER"), ("Damper, fire and smoke", "IfcDamper.FIRESMOKEDAMPER"),
                ("Damper, non return", "IfcDamper.BACKDRAFTDAMPER"), ("Damper, smoke", "IfcDamper.SMOKEDAMPER"),
                ("Damper, volume control", "IfcDamper.BALANCINGDAMPER"), ("Dehumidifier", "IfcUnitaryEquipment.DEHUMIDIFIER"),
                ("Distribution board", "IfcElectricDistributionBoard.DISTRIBUTIONBOARD"),
                ("Distribution board, consumer unit", "IfcElectricDistributionBoard.CONSUMERUNIT"),
                ("Distribution board, switchboard", "IfcElectricDistributionBoard.SWITCHBOARD"), ("Duct fitting", "IfcDuctFitting"),
                ("Electric appliance", "IfcElectricAppliance"), ("Electric appliance, hand dryer", "IfcElectricAppliance.HANDDRYER"),
                ("Fan", "IfcFan"), ("Filter or water treatment", "IfcFilter"), ("Filter, strainer", "IfcFilter.STRAINER"),
                ("Fire suppression", "IfcFireSuppressionTerminal"), ("Gauge", "IfcFlowInstrument"), ("Generator", "IfcElectricGenerator"),
                ("Heat exchanger", "IfcHeatExchanger"), ("Heat recovery unit", "IfcAirToAirHeatRecovery"), ("Humidifier", "IfcHumidifier"),
                ("Interceptor", "IfcInterceptor"), ("Junction box", "IfcJunctionBox"), ("Light fitting", "IfcLightFixture"),
                ("Meter", "IfcFlowMeter"), ("Meter, energy", "IfcFlowMeter.ENERGYMETER"), ("Meter, gas", "IfcFlowMeter.GASMETER"),
                ("Meter, water", "IfcFlowMeter.WATERMETER"), ("No particular class", "IfcBuildingElementProxy"), ("Outlet", "IfcOutlet"),
                ("Outlet, audio visual", "IfcOutlet.AUDIOVISUALOUTLET"), ("Outlet, data", "IfcOutlet.DATAOUTLET"),
                ("Outlet, power", "IfcOutlet.POWEROUTLET"), ("Packaged equipment", "IfcUnitaryEquipment"), ("Pipe fitting", "IfcPipeFitting"),
                ("Power storage", "IfcElectricFlowStorageDevice"), ("Pump", "IfcPump"), ("Radiator or heater", "IfcSpaceHeater"),
                ("Sanitary ware", "IfcSanitaryTerminal"), ("Sensor", "IfcSensor"), ("Sensor, CO2", "IfcSensor.CO2SENSOR"),
                ("Sensor, fire", "IfcSensor.FIRESENSOR"), ("Sensor, heat", "IfcSensor.HEATSENSOR"), ("Sensor, movement", "IfcSensor.MOVEMENTSENSOR"),
                ("Sensor, smoke", "IfcSensor.SMOKESENSOR"), ("Sensor, temperature", "IfcSensor.TEMPERATURESENSOR"),
                ("Solar, collector", "IfcSolarDevice.SOLARCOLLECTOR"), ("Solar, PV panel", "IfcSolarDevice.SOLARPANEL"),
                ("Support or bracket", "IfcDiscreteAccessory"), ("Switch", "IfcSwitchingDevice"), ("Switch, dimmer", "IfcSwitchingDevice.DIMMERSWITCH"),
                ("Switch, emergency stop", "IfcSwitchingDevice.EMERGENCYSTOP"), ("Switch, isolator", "IfcSwitchingDevice.SWITCHDISCONNECTOR"),
                ("Switch, light", "IfcSwitchingDevice.TOGGLESWITCH"), ("Tank", "IfcTank"), ("Tank, expansion", "IfcTank.EXPANSION"),
                ("Tank, storage", "IfcTank.STORAGE"), ("Thermostat", "IfcUnitaryControlElement.THERMOSTAT"), ("Transformer", "IfcTransformer"),
                ("Valve", "IfcValve"), ("Valve, air admittance", "IfcValve.ANTIVACUUM"), ("Valve, air release", "IfcValve.AIRRELEASE"),
                ("Valve, commissioning", "IfcValve.COMMISSIONING"), ("Valve, double regulating", "IfcValve.DOUBLEREGULATING"),
                ("Valve, isolating", "IfcValve.ISOLATING"), ("Valve, mixing", "IfcValve.MIXING"), ("Valve, non return", "IfcValve.CHECK"),
                ("Valve, pressure reducing", "IfcValve.PRESSUREREDUCING"), ("Valve, pressure relief", "IfcValve.PRESSURERELIEF"),
                ("Valve, regulating", "IfcValve.REGULATING"), ("Valve, tap", "IfcValve.FAUCET"), ("VAV or air terminal box", "IfcAirTerminalBox"),
                ("VAV, constant volume", "IfcAirTerminalBox.CONSTANTFLOW"), ("Waste or floor drain", "IfcWasteTerminal"),
            };
            return names.OrderBy(n => n.Item1, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Classes IFC 2x3 has no counterpart for, or whose type its Coordination View does not allow: the general class that holds them.
        private static readonly Dictionary<string, string> Older = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "IfcSpaceHeater", "IfcEnergyConversionDevice" }, { "IfcSolarDevice", "IfcEnergyConversionDevice" },
            { "IfcElectricDistributionBoard", "IfcFlowController" }, { "IfcUnitaryControlElement", "IfcDistributionControlElement" },
            { "IfcAudioVisualAppliance", "IfcElectricApplianceType" }, { "IfcCommunicationsAppliance", "IfcElectricApplianceType" },
            { "IfcInterceptor", "IfcFlowTreatmentDevice" }, { "IfcDiscreteAccessory", "IfcDiscreteAccessory" },
            { "IfcBuildingElementProxy", "IfcBuildingElementProxy" },
        };

        /// <summary>
        /// The text for "Export Type to IFC As" in one file version. In IFC 2x3 the element's class is general and the type's is specific,
        /// so there the type is named; a predefined type goes with it only where the class itself carries over.
        /// </summary>
        public static string ClassFor(string ifcClass, bool ifc4)
        {
            if (ifc4) return ifcClass;
            int dot = ifcClass.IndexOf('.');
            string name = dot < 0 ? ifcClass : ifcClass.Substring(0, dot);
            string older;
            if (Older.TryGetValue(name, out older)) return older;
            return (name.EndsWith("Type", StringComparison.OrdinalIgnoreCase) ? name : name + "Type") + (dot < 0 ? "" : ifcClass.Substring(dot));
        }

        // ============================================================
        // the model
        // ============================================================

        /// <summary>The family types placed in the model (or shown in one view) that a rule may act on.</summary>
        internal static List<FamilySymbol> UsedTypes(Document doc, ElementId viewId)
        {
            bool one = viewId != null && viewId != ElementId.InvalidElementId && doc.GetElement(viewId) is View;
            var seen = new HashSet<long>();
            var types = new List<FamilySymbol>();
            using (var collector = one ? new FilteredElementCollector(doc, viewId) : new FilteredElementCollector(doc))
            {
                foreach (Element element in collector.OfClass(typeof(FamilyInstance)))
                {
                    Category category = element.Category;
                    if (category == null || !Categories.ContainsKey(category.Id.Value)) continue;
                    ElementId id = element.GetTypeId();
                    if (id == null || !seen.Add(id.Value)) continue;
                    var type = doc.GetElement(id) as FamilySymbol;
                    if (type != null) types.Add(type);
                }
            }
            return types;
        }

        internal static string NameOf(FamilySymbol type) { return type.FamilyName + ": " + type.Name; }

        /// <summary>"Family: Type" of every type in use that the rules may act on and that has no class of its own. For the editor.</summary>
        public static List<string> NamesInUse(Document doc)
        {
            if (doc == null) return new List<string>();
            return UsedTypes(doc, null).Where(t => OwnClass(t).Length == 0).Select(NameOf).Distinct()
                                       .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string OwnClass(Element type)
        {
            Parameter parameter = type.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
            return parameter == null ? "" : (parameter.AsString() ?? "").Trim();
        }

        /// <summary>One export's worth of rules. Apply inside the open transaction, Restore before it ends, whatever happened between.</summary>
        internal sealed class Session
        {
            private readonly Document doc;
            private readonly Action<string> log;
            private readonly List<(ElementId Type, string Before)> changed = new List<(ElementId, string)>();
            /// <summary>Anything the user should hear about. "" when there is nothing.</summary>
            public string Problem = "";

            public Session(Document doc, Action<string> log)
            {
                this.doc = doc;
                this.log = log ?? (text => { });
            }

            public void Apply(ElementId viewId, string stored, bool ifc4)
            {
                List<FamilyRule> rules = Read(stored);
                if (rules.Count == 0) return;
                try { ApplyRules(viewId, rules, ifc4); }
                catch (Exception error)
                {
                    Problem = "The family rules stopped part way: " + error.Message;
                    log("IFC family rules: stopped - " + error);
                }
            }

            private void ApplyRules(ElementId viewId, List<FamilyRule> rules, bool ifc4)
            {
                var watch = Stopwatch.StartNew();
                int own = 0, none = 0;
                var unmatched = new List<string>();
                var blocked = new List<string>();
                foreach (FamilySymbol type in UsedTypes(doc, viewId))
                {
                    string name = NameOf(type);
                    Parameter parameter = type.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
                    if (parameter == null) { none++; continue; }
                    if ((parameter.AsString() ?? "").Trim().Length > 0) { own++; continue; }
                    FamilyRule rule = Find(rules, name);
                    if (rule == null) { unmatched.Add(name); continue; }
                    string before = parameter.AsString();
                    try
                    {
                        if (parameter.IsReadOnly || !Editable(type.Id) || !parameter.Set(ClassFor(rule.Class, ifc4)))
                        {
                            blocked.Add(name);
                            continue;
                        }
                    }
                    catch (Exception error)
                    {
                        blocked.Add(name);
                        log("IFC family rules: " + name + " - " + error.Message);
                        continue;
                    }
                    changed.Add((type.Id, before));
                    log("IFC family rules: " + name + " -> " + ClassFor(rule.Class, ifc4) + " (" + rule.Words + ")");
                }
                log("IFC family rules: " + rules.Count + " rules, " + changed.Count + " types matched, " + own + " have their own class, " +
                    unmatched.Count + " matched nothing, " + blocked.Count + " could not be changed, " + none + " without the parameter, " +
                    watch.ElapsedMilliseconds + " ms");
                if (unmatched.Count > 0) log("IFC family rules: no rule for " + string.Join(", ", unmatched));
                if (blocked.Count > 0)
                    Problem = blocked.Count + " family type" + (blocked.Count == 1 ? "" : "s") + " could not take the class of a family rule" +
                              (doc.IsWorkshared ? " (another user has them borrowed, or they are newer in the central model)" : "") + ": " +
                              string.Join(", ", blocked.Take(5)) + (blocked.Count > 5 ? " and " + (blocked.Count - 5) + " more" : "") + ".";
                else if (none > 0 && changed.Count == 0)
                    Problem = "The family rules had no effect: these family types have no \"Export Type to IFC As\" parameter.";
            }

            /// <summary>False for a type another user holds, or that has changed in the central model since: Revit would refuse the change.</summary>
            private bool Editable(ElementId id)
            {
                if (!doc.IsWorkshared || doc.IsDetached) return true;
                if (WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser) return false;
                ModelUpdatesStatus status = WorksharingUtils.GetModelUpdatesStatus(doc, id);
                return status == ModelUpdatesStatus.CurrentWithCentral || status == ModelUpdatesStatus.NotYetInCentral;
            }

            /// <summary>Put every type back. The rollback does it too; this is for the export that has to be committed.</summary>
            public void Restore()
            {
                foreach (var item in changed)
                {
                    try
                    {
                        Parameter parameter = doc.GetElement(item.Type)?.get_Parameter(BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS);
                        if (parameter != null) parameter.Set(item.Before ?? "");
                    }
                    catch (Exception error) { log("IFC family rules: a type could not be put back - " + error.Message); }
                }
                changed.Clear();
            }
        }
    }
}
