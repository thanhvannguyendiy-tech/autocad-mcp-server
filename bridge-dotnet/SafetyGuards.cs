using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace AutoCADMcpBridge
{
    internal static class SafetyGuards
    {
        private static readonly HashSet<string> WriteActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "save_drawing",
            "create_or_update_layer",
            "draw_entities",
            "modify_entities",
            "run_lisp",
            "send_command"
        };

        public static bool IsWriteAction(string action)
        {
            if (string.IsNullOrEmpty(action))
            {
                return false;
            }
            return WriteActions.Contains(action);
        }

        public static Dictionary<string, object> GetActiveDrawingSafetyContext(Document doc)
        {
            int insUnitsCode = -1;
            string insUnitsName = "Unknown";
            int lunits = -1;
            int measurement = -1;
            string clayer = "";
            bool isReadOnly = false;
            string drawingName = "";

            if (doc != null)
            {
                isReadOnly = doc.IsReadOnly;
                try
                {
                    drawingName = Path.GetFileName(doc.Name);
                }
                catch
                {
                    drawingName = doc.Name ?? "";
                }

                try
                {
                    object rawIns = AcadApp.GetSystemVariable("INSUNITS");
                    if (rawIns != null)
                    {
                        insUnitsCode = Convert.ToInt32(rawIns);
                        insUnitsName = MapInsUnits(insUnitsCode);
                    }
                }
                catch { }

                try
                {
                    object rawLunits = AcadApp.GetSystemVariable("LUNITS");
                    if (rawLunits != null) lunits = Convert.ToInt32(rawLunits);
                }
                catch { }

                try
                {
                    object rawMeas = AcadApp.GetSystemVariable("MEASUREMENT");
                    if (rawMeas != null) measurement = Convert.ToInt32(rawMeas);
                }
                catch { }

                try
                {
                    object rawClayer = AcadApp.GetSystemVariable("CLAYER");
                    if (rawClayer != null) clayer = rawClayer.ToString();
                }
                catch { }
            }

            return new Dictionary<string, object>
            {
                { "drawingName", drawingName },
                { "isReadOnly", isReadOnly },
                { "insUnitsCode", insUnitsCode },
                { "insUnitsName", insUnitsName },
                { "activeUnits", NormalizeUnitName(insUnitsName) },
                { "lunits", lunits },
                { "measurement", measurement },
                { "clayer", clayer }
            };
        }

        public static string MapInsUnits(int code)
        {
            switch (code)
            {
                case 0: return "Unitless";
                case 1: return "Inches";
                case 2: return "Feet";
                case 4: return "Millimeters";
                case 5: return "Centimeters";
                case 6: return "Meters";
                case 21: return "Feet";
                default: return "Code:" + code.ToString();
            }
        }

        public static string NormalizeUnitName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "Unknown";
            }

            string lower = raw.Trim().ToLowerInvariant();
            if (lower == "m" || lower == "meter" || lower == "meters" || lower == "metre" || lower == "metres")
            {
                return "Meters";
            }
            if (lower == "mm" || lower == "millimeter" || lower == "millimeters" || lower == "millimetre" || lower == "millimetres")
            {
                return "Millimeters";
            }
            if (lower == "cm" || lower == "centimeter" || lower == "centimeters")
            {
                return "Centimeters";
            }
            if (lower == "ft" || lower == "foot" || lower == "feet" || lower == "usfoot" || lower == "ussurveyfoot" || lower == "internationalfoot")
            {
                return "Feet";
            }
            if (lower == "in" || lower == "inch" || lower == "inches")
            {
                return "Inches";
            }
            if (lower == "unitless" || lower == "none")
            {
                return "Unitless";
            }
            return raw.Trim();
        }

        public static void ValidateAndPrepareWrite(
            string action,
            Dictionary<string, object> p,
            out Dictionary<string, object> dryRunResponse)
        {
            dryRunResponse = null;
            if (!IsWriteAction(action))
            {
                return;
            }
            if (p == null)
            {
                p = new Dictionary<string, object>();
            }

            bool dryRun = JsonHelper.GetBool(p, "dryRun", false);
            string expectedUnits = JsonHelper.GetString(p, "expectedUnits", "").Trim();
            string coordOrder = JsonHelper.GetString(p, "coordinateOrder", "EN").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(coordOrder))
            {
                coordOrder = "EN";
            }
            if (coordOrder != "EN" && coordOrder != "NE")
            {
                throw new ArgumentException(string.Format(
                    "Invalid coordinateOrder '{0}'. Allowed values are 'EN' (Easting, Northing) or 'NE' (Northing, Easting).",
                    coordOrder));
            }

            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            Dictionary<string, object> ctx = GetActiveDrawingSafetyContext(doc);
            string activeUnits = JsonHelper.GetString(ctx, "activeUnits", "Unknown");
            string insUnitsName = JsonHelper.GetString(ctx, "insUnitsName", "Unknown");
            int insUnitsCode = JsonHelper.GetInt(ctx, "insUnitsCode", -1);
            string drawingName = JsonHelper.GetString(ctx, "drawingName", "");
            bool isReadOnly = JsonHelper.GetBool(ctx, "isReadOnly", false);

            if (doc != null)
            {
                if (!dryRun && isReadOnly && !string.Equals(action, "save_drawing", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Active drawing is open read-only. Re-open with write access or use save_drawing (Save As) to a new path.");
                }

                if (!string.IsNullOrEmpty(expectedUnits))
                {
                    string normExpected = NormalizeUnitName(expectedUnits);
                    if (!string.Equals(normExpected, activeUnits, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(string.Format(
                            "Unit mismatch: expected '{0}' but active drawing uses '{1}' (INSUNITS={2}, {3}).",
                            expectedUnits,
                            activeUnits,
                            insUnitsCode,
                            insUnitsName));
                    }
                }
            }

            string coordOrderApplied = "EN";
            if (coordOrder == "NE")
            {
                SwapPayloadCoordinates(p);
                coordOrderApplied = "NE->EN";
            }

            if (dryRun)
            {
                int estimatedCount = EstimateItemCount(p);
                Dictionary<string, object> bounds = ComputeInputBounds(p);

                dryRunResponse = new Dictionary<string, object>
                {
                    { "dryRun", true },
                    { "wouldMutate", true },
                    { "action", action },
                    { "activeDrawing", drawingName },
                    { "isReadOnly", isReadOnly },
                    { "activeUnits", activeUnits },
                    { "insUnitsCode", insUnitsCode },
                    { "coordinateOrder", coordOrderApplied },
                    { "estimatedItemCount", estimatedCount },
                    { "inputBounds", bounds },
                    { "guardChecks", "PASSED" },
                    { "message", "Dry-run preview succeeded. No objects were written to the drawing." }
                };
            }
        }

        private static void SwapPayloadCoordinates(Dictionary<string, object> p)
        {
            object pointsObj;
            if (p.TryGetValue("points", out pointsObj) && pointsObj is List<object>)
            {
                SwapPointList((List<object>)pointsObj);
            }

            object entitiesObj;
            if (p.TryGetValue("entities", out entitiesObj) && entitiesObj is List<object>)
            {
                List<object> entities = (List<object>)entitiesObj;
                foreach (object item in entities)
                {
                    Dictionary<string, object> ent = item as Dictionary<string, object>;
                    if (ent == null) continue;
                    SwapNamedPointField(ent, "start");
                    SwapNamedPointField(ent, "end");
                    SwapNamedPointField(ent, "center");
                    SwapNamedPointField(ent, "position");

                    object entPoints;
                    if (ent.TryGetValue("points", out entPoints) && entPoints is List<object>)
                    {
                        SwapPointList((List<object>)entPoints);
                    }
                }
            }
        }

        private static void SwapNamedPointField(Dictionary<string, object> dict, string key)
        {
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return;
            SwapSinglePoint(val);
        }

        private static void SwapPointList(List<object> list)
        {
            foreach (object pt in list)
            {
                if (pt != null) SwapSinglePoint(pt);
            }
        }

        private static void SwapSinglePoint(object pt)
        {
            Dictionary<string, object> dict = pt as Dictionary<string, object>;
            if (dict != null)
            {
                object xVal;
                object yVal;
                if (dict.TryGetValue("x", out xVal) && dict.TryGetValue("y", out yVal))
                {
                    dict["x"] = yVal;
                    dict["y"] = xVal;
                }
                return;
            }

            List<object> arr = pt as List<object>;
            if (arr != null && arr.Count >= 2)
            {
                object tmp = arr[0];
                arr[0] = arr[1];
                arr[1] = tmp;
            }
        }

        private static int EstimateItemCount(Dictionary<string, object> p)
        {
            string[] listKeys = new string[] { "entities", "handles", "points" };
            foreach (string key in listKeys)
            {
                object val;
                if (p.TryGetValue(key, out val) && val is List<object>)
                {
                    return ((List<object>)val).Count;
                }
            }
            return 1;
        }

        private static Dictionary<string, object> ComputeInputBounds(Dictionary<string, object> p)
        {
            bool hasAny = false;
            double minX = double.MaxValue;
            double minY = double.MaxValue;
            double maxX = double.MinValue;
            double maxY = double.MinValue;

            object pointsObj;
            if (p.TryGetValue("points", out pointsObj) && pointsObj is List<object>)
            {
                AccumulatePointList((List<object>)pointsObj, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
            }

            object entitiesObj;
            if (p.TryGetValue("entities", out entitiesObj) && entitiesObj is List<object>)
            {
                foreach (object item in (List<object>)entitiesObj)
                {
                    Dictionary<string, object> ent = item as Dictionary<string, object>;
                    if (ent == null) continue;
                    AccumulateNamedPoint(ent, "start", ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
                    AccumulateNamedPoint(ent, "end", ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
                    AccumulateNamedPoint(ent, "center", ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
                    AccumulateNamedPoint(ent, "position", ref hasAny, ref minX, ref minY, ref maxX, ref maxY);

                    object entPoints;
                    if (ent.TryGetValue("points", out entPoints) && entPoints is List<object>)
                    {
                        AccumulatePointList((List<object>)entPoints, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
                    }
                }
            }

            if (!hasAny) return null;

            return new Dictionary<string, object>
            {
                { "minX", JsonHelper.SafeDouble(minX) },
                { "minY", JsonHelper.SafeDouble(minY) },
                { "maxX", JsonHelper.SafeDouble(maxX) },
                { "maxY", JsonHelper.SafeDouble(maxY) }
            };
        }

        private static void AccumulateNamedPoint(
            Dictionary<string, object> dict, string key,
            ref bool hasAny, ref double minX, ref double minY, ref double maxX, ref double maxY)
        {
            object val;
            if (dict.TryGetValue(key, out val) && val != null)
            {
                AccumulateSinglePoint(val, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
            }
        }

        private static void AccumulatePointList(
            List<object> list,
            ref bool hasAny, ref double minX, ref double minY, ref double maxX, ref double maxY)
        {
            foreach (object pt in list)
            {
                if (pt != null) AccumulateSinglePoint(pt, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
            }
        }

        private static void AccumulateSinglePoint(
            object pt,
            ref bool hasAny, ref double minX, ref double minY, ref double maxX, ref double maxY)
        {
            double x;
            double y;
            Dictionary<string, object> dict = pt as Dictionary<string, object>;
            if (dict != null)
            {
                object xObj;
                object yObj;
                if (dict.TryGetValue("x", out xObj) && dict.TryGetValue("y", out yObj) &&
                    TryToFiniteDouble(xObj, out x) && TryToFiniteDouble(yObj, out y))
                {
                    UpdateBounds(x, y, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
                }
                return;
            }

            List<object> arr = pt as List<object>;
            if (arr != null && arr.Count >= 2 &&
                TryToFiniteDouble(arr[0], out x) && TryToFiniteDouble(arr[1], out y))
            {
                UpdateBounds(x, y, ref hasAny, ref minX, ref minY, ref maxX, ref maxY);
            }
        }

        private static bool TryToFiniteDouble(object val, out double result)
        {
            result = 0.0;
            if (val == null) return false;
            try
            {
                double d = Convert.ToDouble(val);
                if (double.IsNaN(d) || double.IsInfinity(d)) return false;
                result = d;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void UpdateBounds(
            double x, double y,
            ref bool hasAny, ref double minX, ref double minY, ref double maxX, ref double maxY)
        {
            hasAny = true;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
    }
}
