using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcadEntity = Autodesk.AutoCAD.DatabaseServices.Entity;

namespace AutoCADMcpBridge
{
    internal static class DrawingHandlers
    {
        public static Document RequireActiveDocument()
        {
            Document doc = AcadApp.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                throw new InvalidOperationException("No active drawing is open in AutoCAD. Use acad_open_drawing or acad_new_drawing first.");
            }
            return doc;
        }

        public static Dictionary<string, object> GetStatus()
        {
            DocumentCollection dm = AcadApp.DocumentManager;
            Document activeDoc = dm.MdiActiveDocument;

            List<object> openDocs = new List<object>();
            foreach (Document d in dm)
            {
                openDocs.Add(new Dictionary<string, object>
                {
                    { "name", d.Name },
                    { "fileName", Path.GetFileName(d.Name) },
                    { "isActive", activeDoc != null && ReferenceEquals(d, activeDoc) },
                    { "isReadOnly", d.IsReadOnly },
                    { "isNamedDrawing", d.IsNamedDrawing }
                });
            }

            Dictionary<string, object> activeInfo = null;
            if (activeDoc != null)
            {
                Dictionary<string, object> ctx = SafetyGuards.GetActiveDrawingSafetyContext(activeDoc);
                object cmdActive = null;
                object dbMod = null;
                try { cmdActive = AcadApp.GetSystemVariable("CMDACTIVE"); } catch { }
                try { dbMod = AcadApp.GetSystemVariable("DBMOD"); } catch { }

                activeInfo = new Dictionary<string, object>
                {
                    { "name", activeDoc.Name },
                    { "fileName", Path.GetFileName(activeDoc.Name) },
                    { "isReadOnly", activeDoc.IsReadOnly },
                    { "isNamedDrawing", activeDoc.IsNamedDrawing },
                    { "commandInProgress", activeDoc.CommandInProgress ?? "" },
                    { "cmdActive", cmdActive },
                    { "insUnits", JsonHelper.GetInt(ctx, "insUnitsCode", -1) },
                    { "insUnitsName", JsonHelper.GetString(ctx, "insUnitsName", "Unknown") },
                    { "lunits", JsonHelper.GetInt(ctx, "lunits", -1) },
                    { "measurement", JsonHelper.GetInt(ctx, "measurement", -1) },
                    { "clayer", JsonHelper.GetString(ctx, "clayer", "") },
                    { "hasUnsavedChanges", dbMod != null && Convert.ToInt32(dbMod) != 0 }
                };
            }

            return new Dictionary<string, object>
            {
                { "connected", true },
                { "bridgeVersion", BridgePlugin.BridgeVersion },
                { "port", BridgePlugin.Port },
                { "requestCount", BridgePlugin.RequestCount },
                { "acadVersion", AcadApp.Version != null ? AcadApp.Version.ToString() : "" },
                { "product", "Autodesk AutoCAD" },
                { "openDocumentsCount", openDocs.Count },
                { "openDocuments", openDocs },
                { "activeDocument", activeInfo }
            };
        }

        public static Dictionary<string, object> OpenDrawing(Dictionary<string, object> p)
        {
            string filePath = JsonHelper.RequireString(p, "filePath");
            bool readOnly = JsonHelper.GetBool(p, "readOnly", false);

            string fullPath = Path.GetFullPath(filePath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("Drawing file not found: " + fullPath, fullPath);
            }

            DocumentCollection dm = AcadApp.DocumentManager;
            foreach (Document existing in dm)
            {
                if (string.Equals(Path.GetFullPath(existing.Name), fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    dm.MdiActiveDocument = existing;
                    return new Dictionary<string, object>
                    {
                        { "opened", true },
                        { "alreadyOpen", true },
                        { "name", existing.Name },
                        { "isReadOnly", existing.IsReadOnly }
                    };
                }
            }

            Document doc = DocumentCollectionExtension.Open(dm, fullPath, readOnly);
            dm.MdiActiveDocument = doc;
            if (doc != null && doc.Database != null)
            {
                HostApplicationServices.WorkingDatabase = doc.Database;
            }
            return new Dictionary<string, object>
            {
                { "opened", true },
                { "alreadyOpen", false },
                { "name", doc.Name },
                { "isReadOnly", doc.IsReadOnly }
            };
        }

        public static Dictionary<string, object> NewDrawing(Dictionary<string, object> p)
        {
            string templatePath = JsonHelper.GetString(p, "templatePath", "");
            if (string.IsNullOrWhiteSpace(templatePath))
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string[] defaultCandidates = new string[]
                {
                    Path.Combine(localApp, @"Autodesk\AutoCAD 2024\R24.3\enu\Template\acadiso.dwt"),
                    Path.Combine(localApp, @"Autodesk\AutoCAD 2023\R24.2\enu\Template\acadiso.dwt"),
                    Path.Combine(localApp, @"Autodesk\AutoCAD 2022\R24.1\enu\Template\acadiso.dwt"),
                    Path.Combine(localApp, @"Autodesk\C3D 2022\enu\Template\acadiso.dwt"),
                    "acadiso.dwt"
                };
                foreach (string candidate in defaultCandidates)
                {
                    if (File.Exists(candidate))
                    {
                        templatePath = candidate;
                        break;
                    }
                }
                if (string.IsNullOrWhiteSpace(templatePath))
                {
                    templatePath = "acadiso.dwt";
                }
            }

            DocumentCollection dm = AcadApp.DocumentManager;
            Document doc = DocumentCollectionExtension.Add(dm, templatePath);
            dm.MdiActiveDocument = doc;
            if (doc != null && doc.Database != null)
            {
                HostApplicationServices.WorkingDatabase = doc.Database;
            }
            return new Dictionary<string, object>
            {
                { "created", true },
                { "name", doc.Name },
                { "templateUsed", templatePath }
            };
        }

        public static Dictionary<string, object> SaveDrawing(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            string saveAsPath = JsonHelper.GetString(p, "filePath", "");

            string targetPath;
            if (!string.IsNullOrWhiteSpace(saveAsPath))
            {
                targetPath = Path.GetFullPath(saveAsPath);
                string dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }
            else
            {
                if (!doc.IsNamedDrawing)
                {
                    throw new InvalidOperationException("Current drawing has not been saved yet. Provide 'filePath' to save it.");
                }
                targetPath = doc.Name;
            }

            using (DocumentLock dl = doc.LockDocument())
            {
                doc.Database.SaveAs(targetPath, DwgVersion.Current);
            }

            return new Dictionary<string, object>
            {
                { "saved", true },
                { "filePath", targetPath }
            };
        }

        public static Dictionary<string, object> GetDrawingSummary()
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            Dictionary<string, object> ctx = SafetyGuards.GetActiveDrawingSafetyContext(doc);

            Dictionary<string, int> entityCounts = new Dictionary<string, int>();
            List<string> layoutNames = new List<string>();
            int totalEntities = 0;
            int layerCount = 0;
            int blockCount = 0;

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    if (!btr.IsLayout && !btr.IsAnonymous)
                    {
                        blockCount++;
                    }
                }

                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId entId in ms)
                {
                    if (entId.IsErased) continue;
                    totalEntities++;
                    string typeName = entId.ObjectClass != null ? entId.ObjectClass.Name : "Unknown";
                    int prev;
                    entityCounts.TryGetValue(typeName, out prev);
                    entityCounts[typeName] = prev + 1;
                }

                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId lid in lt)
                {
                    if (!lid.IsErased) layerCount++;
                }

                DBDictionary layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    layoutNames.Add(entry.Key);
                }

                tr.Commit();
            }

            Dictionary<string, object> countsObj = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in entityCounts)
            {
                countsObj[kv.Key] = kv.Value;
            }

            return new Dictionary<string, object>
            {
                { "drawingName", doc.Name },
                { "activeUnits", JsonHelper.GetString(ctx, "activeUnits", "Unknown") },
                { "insUnitsCode", JsonHelper.GetInt(ctx, "insUnitsCode", -1) },
                { "isReadOnly", doc.IsReadOnly },
                { "totalModelSpaceEntities", totalEntities },
                { "entityCountsByClass", countsObj },
                { "layerCount", layerCount },
                { "blockDefinitionCount", blockCount },
                { "layoutCount", layoutNames.Count },
                { "layouts", layoutNames }
            };
        }

        public static Dictionary<string, object> ListBlocks(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            bool includeAnonymous = JsonHelper.GetBool(p, "includeAnonymous", false);
            bool includeCounts = JsonHelper.GetBool(p, "includeCounts", true);
            string nameContains = JsonHelper.GetString(p, "nameContains", "");

            List<object> blocks = new List<object>();
            List<string> layouts = new List<string>();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                Dictionary<ObjectId, int> insertCounts = new Dictionary<ObjectId, int>();

                if (includeCounts)
                {
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId entId in ms)
                    {
                        if (entId.IsErased) continue;
                        BlockReference br = tr.GetObject(entId, OpenMode.ForRead) as BlockReference;
                        if (br != null)
                        {
                            ObjectId defId = br.DynamicBlockTableRecord.IsNull ? br.BlockTableRecord : br.DynamicBlockTableRecord;
                            int prev;
                            insertCounts.TryGetValue(defId, out prev);
                            insertCounts[defId] = prev + 1;
                        }
                    }
                }

                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                    if (btr.IsLayout) continue;
                    if (!includeAnonymous && btr.IsAnonymous) continue;
                    if (!string.IsNullOrEmpty(nameContains) &&
                        btr.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    int entityCount = 0;
                    foreach (ObjectId childId in btr)
                    {
                        if (!childId.IsErased) entityCount++;
                    }

                    int refCount = 0;
                    insertCounts.TryGetValue(btrId, out refCount);

                    blocks.Add(new Dictionary<string, object>
                    {
                        { "name", btr.Name },
                        { "isDynamic", btr.IsDynamicBlock },
                        { "isAnonymous", btr.IsAnonymous },
                        { "entityCount", entityCount },
                        { "modelSpaceInsertions", refCount },
                        { "comments", btr.Comments ?? "" }
                    });
                }

                DBDictionary layoutDict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layoutDict)
                {
                    layouts.Add(entry.Key);
                }

                tr.Commit();
            }

            return new Dictionary<string, object>
            {
                { "blockCount", blocks.Count },
                { "blocks", blocks },
                { "layoutCount", layouts.Count },
                { "layouts", layouts }
            };
        }
        public static Dictionary<string, object> Zoom(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            Editor ed = doc.Editor;
            string mode = JsonHelper.GetString(p, "mode", "extents").Trim().ToLowerInvariant();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            using (ViewTableRecord view = ed.GetCurrentView())
            {
                Matrix3d wcsToDcs = GetWcsToDcsMatrix(view);
                double minX, minY, maxX, maxY;

                if (mode == "window")
                {
                    Point3d p1 = new Point3d(JsonHelper.GetDouble(p, "minX", 0), JsonHelper.GetDouble(p, "minY", 0), 0).TransformBy(wcsToDcs);
                    Point3d p2 = new Point3d(JsonHelper.GetDouble(p, "maxX", 100), JsonHelper.GetDouble(p, "maxY", 100), 0).TransformBy(wcsToDcs);
                    minX = Math.Min(p1.X, p2.X);
                    minY = Math.Min(p1.Y, p2.Y);
                    maxX = Math.Max(p1.X, p2.X);
                    maxY = Math.Max(p1.Y, p2.Y);
                }
                else if (mode == "center")
                {
                    double cx = JsonHelper.GetDouble(p, "x", 0);
                    double cy = JsonHelper.GetDouble(p, "y", 0);
                    double height = JsonHelper.GetDouble(p, "height", 100);
                    if (height <= 0) height = 100;
                    double aspect = view.Height > 1e-6 ? (view.Width / view.Height) : 1.6;
                    Point3d cDcs = new Point3d(cx, cy, 0).TransformBy(wcsToDcs);
                    view.CenterPoint = new Point2d(cDcs.X, cDcs.Y);
                    view.Height = height;
                    view.Width = height * aspect;
                    ed.SetCurrentView(view);
                    ed.UpdateScreen();
                    tr.Commit();
                    return new Dictionary<string, object>
                    {
                        { "zoomed", true },
                        { "mode", "center" },
                        { "center", new Dictionary<string, object> { { "x", cx }, { "y", cy } } },
                        { "height", height }
                    };
                }
                else if (mode == "entity")
                {
                    string handle = JsonHelper.RequireString(p, "handle");
                    ObjectId entId;
                    if (!JsonHelper.TryParseHandle(db, handle, out entId))
                    {
                        throw new ArgumentException("Entity handle not found: " + handle);
                    }
                    AcadEntity ent = tr.GetObject(entId, OpenMode.ForRead) as AcadEntity;
                    if (ent == null)
                    {
                        throw new ArgumentException("Handle does not refer to a drawable entity: " + handle);
                    }
                    Extents3d ext = ent.GeometricExtents;
                    Point3d p1 = ext.MinPoint.TransformBy(wcsToDcs);
                    Point3d p2 = ext.MaxPoint.TransformBy(wcsToDcs);
                    minX = Math.Min(p1.X, p2.X);
                    minY = Math.Min(p1.Y, p2.Y);
                    maxX = Math.Max(p1.X, p2.X);
                    maxY = Math.Max(p1.Y, p2.Y);
                }
                else
                {
                    db.UpdateExt(true);
                    Extents3d ext;
                    bool hasExt = false;
                    if (db.Extmin.X <= db.Extmax.X && db.Extmin.Y <= db.Extmax.Y && db.Extmin.X > -1e19 && db.Extmax.X < 1e19)
                    {
                        ext = new Extents3d(db.Extmin, db.Extmax);
                        hasExt = true;
                    }
                    else
                    {
                        ext = new Extents3d();
                        BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                        foreach (ObjectId id in ms)
                        {
                            try
                            {
                                AcadEntity ent = tr.GetObject(id, OpenMode.ForRead) as AcadEntity;
                                if (ent != null)
                                {
                                    ext.AddExtents(ent.GeometricExtents);
                                    hasExt = true;
                                }
                            }
                            catch { }
                        }
                    }

                    if (!hasExt)
                    {
                        tr.Commit();
                        return new Dictionary<string, object> { { "zoomed", false }, { "reason", "ModelSpace is empty." } };
                    }
                    Point3d p1 = ext.MinPoint.TransformBy(wcsToDcs);
                    Point3d p2 = ext.MaxPoint.TransformBy(wcsToDcs);
                    minX = Math.Min(p1.X, p2.X);
                    minY = Math.Min(p1.Y, p2.Y);
                    maxX = Math.Max(p1.X, p2.X);
                    maxY = Math.Max(p1.Y, p2.Y);
                }

                double w = Math.Max(maxX - minX, 1.0);
                double h = Math.Max(maxY - minY, 1.0);
                double margin = JsonHelper.GetDouble(p, "marginFactor", 1.15);
                if (margin < 1.0) margin = 1.0;

                double aspectRatio = view.Height > 1e-6 ? (view.Width / view.Height) : 1.6;
                double newW = w * margin;
                double newH = h * margin;
                if (newW / newH > aspectRatio)
                {
                    newH = newW / aspectRatio;
                }
                else
                {
                    newW = newH * aspectRatio;
                }

                view.CenterPoint = new Point2d((minX + maxX) * 0.5, (minY + maxY) * 0.5);
                view.Width = newW;
                view.Height = newH;
                ed.SetCurrentView(view);
                ed.UpdateScreen();
                tr.Commit();

                return new Dictionary<string, object>
                {
                    { "zoomed", true },
                    { "mode", mode },
                    { "boundsDcs", new Dictionary<string, object>
                        {
                            { "minX", JsonHelper.SafeDouble(minX) },
                            { "minY", JsonHelper.SafeDouble(minY) },
                            { "maxX", JsonHelper.SafeDouble(maxX) },
                            { "maxY", JsonHelper.SafeDouble(maxY) }
                        }
                    }
                };
            }
        }

        private static Matrix3d GetWcsToDcsMatrix(ViewTableRecord view)
        {
            Matrix3d dcsToWcs = Matrix3d.PlaneToWorld(view.ViewDirection);
            dcsToWcs = Matrix3d.Displacement(view.Target - Point3d.Origin) * dcsToWcs;
            dcsToWcs = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) * dcsToWcs;
            return dcsToWcs.Inverse();
        }

        public static Dictionary<string, object> ListLayers(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            bool includeCounts = JsonHelper.GetBool(p, "includeCounts", false);

            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<object> layers = new List<object>();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (includeCounts)
                {
                    BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                    foreach (ObjectId entId in ms)
                    {
                        AcadEntity ent = tr.GetObject(entId, OpenMode.ForRead) as AcadEntity;
                        if (ent != null)
                        {
                            int c;
                            counts.TryGetValue(ent.Layer, out c);
                            counts[ent.Layer] = c + 1;
                        }
                    }
                }

                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                ObjectId currentLayerId = db.Clayer;

                foreach (ObjectId lid in lt)
                {
                    LayerTableRecord ltr = tr.GetObject(lid, OpenMode.ForRead) as LayerTableRecord;
                    if (ltr == null) continue;
                    Dictionary<string, object> item = new Dictionary<string, object>
                    {
                        { "name", ltr.Name },
                        { "colorIndex", ltr.Color != null ? (int)ltr.Color.ColorIndex : 7 },
                        { "isOff", ltr.IsOff },
                        { "isFrozen", ltr.IsFrozen },
                        { "isLocked", ltr.IsLocked },
                        { "isPlottable", ltr.IsPlottable },
                        { "isCurrent", lid == currentLayerId }
                    };
                    if (includeCounts)
                    {
                        int c;
                        counts.TryGetValue(ltr.Name, out c);
                        item["modelSpaceEntityCount"] = c;
                    }
                    layers.Add(item);
                }
                tr.Commit();
            }

            return new Dictionary<string, object>
            {
                { "count", layers.Count },
                { "layers", layers }
            };
        }

        public static ObjectId EnsureLayer(Database db, Transaction tr, string layerName, int colorIndex)
        {
            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(layerName))
            {
                return lt[layerName];
            }
            lt.UpgradeOpen();
            LayerTableRecord ltr = new LayerTableRecord();
            ltr.Name = layerName;
            if (colorIndex >= 1 && colorIndex <= 255)
            {
                ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, (short)colorIndex);
            }
            ObjectId newId = lt.Add(ltr);
            tr.AddNewlyCreatedDBObject(ltr, true);
            return newId;
        }

        public static Dictionary<string, object> CreateOrUpdateLayer(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            string name = JsonHelper.RequireString(p, "name");
            bool created = false;

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                LayerTableRecord ltr;
                ObjectId layerId;
                if (lt.Has(name))
                {
                    layerId = lt[name];
                    ltr = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForWrite);
                }
                else
                {
                    lt.UpgradeOpen();
                    ltr = new LayerTableRecord();
                    ltr.Name = name;
                    layerId = lt.Add(ltr);
                    tr.AddNewlyCreatedDBObject(ltr, true);
                    created = true;
                }

                if (p.ContainsKey("colorIndex") && p["colorIndex"] != null)
                {
                    int aci = JsonHelper.GetInt(p, "colorIndex", 7);
                    if (aci >= 1 && aci <= 255)
                    {
                        ltr.Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(ColorMethod.ByAci, (short)aci);
                    }
                }
                if (p.ContainsKey("isOff") && p["isOff"] != null)
                {
                    ltr.IsOff = JsonHelper.GetBool(p, "isOff", false);
                }
                if (p.ContainsKey("isLocked") && p["isLocked"] != null)
                {
                    ltr.IsLocked = JsonHelper.GetBool(p, "isLocked", false);
                }
                if (p.ContainsKey("isFrozen") && p["isFrozen"] != null && layerId != db.Clayer)
                {
                    ltr.IsFrozen = JsonHelper.GetBool(p, "isFrozen", false);
                }
                if (JsonHelper.GetBool(p, "setCurrent", false))
                {
                    if (ltr.IsFrozen) ltr.IsFrozen = false;
                    db.Clayer = layerId;
                }

                tr.Commit();
                doc.Editor.UpdateScreen();

                return new Dictionary<string, object>
                {
                    { "name", ltr.Name },
                    { "created", created },
                    { "colorIndex", (int)ltr.Color.ColorIndex },
                    { "isOff", ltr.IsOff },
                    { "isFrozen", ltr.IsFrozen },
                    { "isLocked", ltr.IsLocked },
                    { "isCurrent", db.Clayer == layerId }
                };
            }
        }

        public static Dictionary<string, object> DescribeEntity(AcadEntity ent, Transaction tr)
        {
            Dictionary<string, object> info = new Dictionary<string, object>
            {
                { "handle", ent.Handle.ToString() },
                { "type", ent.GetType().Name },
                { "dxfName", ent.GetRXClass() != null ? ent.GetRXClass().DxfName : "" },
                { "layer", ent.Layer },
                { "colorIndex", ent.ColorIndex }
            };

            Line line = ent as Line;
            if (line != null)
            {
                info["start"] = JsonHelper.PointToDict(line.StartPoint);
                info["end"] = JsonHelper.PointToDict(line.EndPoint);
                info["length"] = JsonHelper.SafeDouble(line.Length);
                return info;
            }

            Polyline pl = ent as Polyline;
            if (pl != null)
            {
                info["closed"] = pl.Closed;
                info["elevation"] = JsonHelper.SafeDouble(pl.Elevation);
                info["length"] = JsonHelper.SafeDouble(pl.Length);
                try { info["area"] = JsonHelper.SafeDouble(pl.Area); } catch { }
                info["vertexCount"] = pl.NumberOfVertices;
                List<object> verts = new List<object>();
                int maxVerts = Math.Min(pl.NumberOfVertices, 100);
                for (int i = 0; i < maxVerts; i++)
                {
                    Point3d pt = pl.GetPoint3dAt(i);
                    verts.Add(new Dictionary<string, object>
                    {
                        { "x", JsonHelper.SafeDouble(pt.X) },
                        { "y", JsonHelper.SafeDouble(pt.Y) },
                        { "z", JsonHelper.SafeDouble(pt.Z) },
                        { "bulge", JsonHelper.SafeDouble(pl.GetBulgeAt(i)) }
                    });
                }
                info["vertices"] = verts;
                if (pl.NumberOfVertices > maxVerts) info["verticesTruncated"] = true;
                return info;
            }

            Polyline3d pl3 = ent as Polyline3d;
            if (pl3 != null)
            {
                info["closed"] = pl3.Closed;
                try { info["length"] = JsonHelper.SafeDouble(pl3.Length); } catch { }
                List<object> verts = new List<object>();
                int count = 0;
                foreach (ObjectId vId in pl3)
                {
                    PolylineVertex3d v = tr.GetObject(vId, OpenMode.ForRead) as PolylineVertex3d;
                    if (v != null)
                    {
                        count++;
                        if (verts.Count < 100) verts.Add(JsonHelper.PointToDict(v.Position));
                    }
                }
                info["vertexCount"] = count;
                info["vertices"] = verts;
                if (count > 100) info["verticesTruncated"] = true;
                return info;
            }

            Circle circle = ent as Circle;
            if (circle != null)
            {
                info["center"] = JsonHelper.PointToDict(circle.Center);
                info["radius"] = JsonHelper.SafeDouble(circle.Radius);
                info["area"] = JsonHelper.SafeDouble(circle.Area);
                return info;
            }

            Arc arc = ent as Arc;
            if (arc != null)
            {
                info["center"] = JsonHelper.PointToDict(arc.Center);
                info["radius"] = JsonHelper.SafeDouble(arc.Radius);
                info["startAngleDeg"] = JsonHelper.SafeDouble(arc.StartAngle * 180.0 / Math.PI);
                info["endAngleDeg"] = JsonHelper.SafeDouble(arc.EndAngle * 180.0 / Math.PI);
                info["length"] = JsonHelper.SafeDouble(arc.Length);
                return info;
            }

            DBPoint ptEnt = ent as DBPoint;
            if (ptEnt != null)
            {
                info["position"] = JsonHelper.PointToDict(ptEnt.Position);
                return info;
            }

            DBText text = ent as DBText;
            if (text != null)
            {
                info["content"] = text.TextString;
                info["position"] = JsonHelper.PointToDict(text.Position);
                info["height"] = JsonHelper.SafeDouble(text.Height);
                info["rotationDeg"] = JsonHelper.SafeDouble(text.Rotation * 180.0 / Math.PI);
                return info;
            }

            MText mtext = ent as MText;
            if (mtext != null)
            {
                info["content"] = mtext.Text;
                info["rawContents"] = mtext.Contents;
                info["position"] = JsonHelper.PointToDict(mtext.Location);
                info["height"] = JsonHelper.SafeDouble(mtext.TextHeight);
                info["rotationDeg"] = JsonHelper.SafeDouble(mtext.Rotation * 180.0 / Math.PI);
                return info;
            }

            BlockReference br = ent as BlockReference;
            if (br != null)
            {
                string blkName = br.Name;
                try
                {
                    if (br.IsDynamicBlock && !br.DynamicBlockTableRecord.IsNull)
                    {
                        BlockTableRecord dynBtr = tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                        if (dynBtr != null) blkName = dynBtr.Name;
                    }
                }
                catch { }
                info["blockName"] = blkName;
                info["position"] = JsonHelper.PointToDict(br.Position);
                info["rotationDeg"] = JsonHelper.SafeDouble(br.Rotation * 180.0 / Math.PI);
                info["scale"] = new Dictionary<string, object>
                {
                    { "x", JsonHelper.SafeDouble(br.ScaleFactors.X) },
                    { "y", JsonHelper.SafeDouble(br.ScaleFactors.Y) },
                    { "z", JsonHelper.SafeDouble(br.ScaleFactors.Z) }
                };
                return info;
            }


            try
            {
                Extents3d ext = ent.GeometricExtents;
                info["extents"] = new Dictionary<string, object>
                {
                    { "min", JsonHelper.PointToDict(ext.MinPoint) },
                    { "max", JsonHelper.PointToDict(ext.MaxPoint) }
                };
            }
            catch { }

            return info;
        }

        public static Dictionary<string, object> QueryEntities(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;

            List<string> typeFilter = JsonHelper.GetStringList(p, "entityTypes");
            HashSet<string> typeSet = null;
            if (typeFilter != null && typeFilter.Count > 0)
            {
                typeSet = new HashSet<string>(typeFilter, StringComparer.OrdinalIgnoreCase);
            }
            string layerFilter = JsonHelper.GetString(p, "layer", null);
            string textContains = JsonHelper.GetString(p, "textContains", null);
            Dictionary<string, object> bounds = JsonHelper.GetDict(p, "bounds");
            int offset = Math.Max(0, JsonHelper.GetInt(p, "offset", 0));
            int limit = Math.Min(2000, Math.Max(1, JsonHelper.GetInt(p, "limit", 200)));

            double bMinX = 0, bMinY = 0, bMaxX = 0, bMaxY = 0;
            bool hasBounds = bounds != null;
            if (hasBounds)
            {
                bMinX = JsonHelper.GetDouble(bounds, "minX", double.MinValue);
                bMinY = JsonHelper.GetDouble(bounds, "minY", double.MinValue);
                bMaxX = JsonHelper.GetDouble(bounds, "maxX", double.MaxValue);
                bMaxY = JsonHelper.GetDouble(bounds, "maxY", double.MaxValue);
            }

            List<object> matched = new List<object>();
            int totalMatched = 0;

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                foreach (ObjectId entId in ms)
                {
                    if (entId.IsErased) continue;
                    AcadEntity ent = tr.GetObject(entId, OpenMode.ForRead) as AcadEntity;
                    if (ent == null) continue;

                    if (typeSet != null)
                    {
                        string clsName = ent.GetType().Name;
                        string dxfName = ent.GetRXClass() != null ? ent.GetRXClass().DxfName : "";
                        if (!typeSet.Contains(clsName) && !typeSet.Contains(dxfName))
                        {
                            continue;
                        }
                    }

                    if (!string.IsNullOrEmpty(layerFilter) && !string.Equals(ent.Layer, layerFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrEmpty(textContains))
                    {
                        string txt = null;
                        DBText t1 = ent as DBText;
                        MText t2 = ent as MText;
                        if (t1 != null) txt = t1.TextString;
                        else if (t2 != null) txt = t2.Text;
                        if (txt == null || txt.IndexOf(textContains, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }
                    }

                    if (hasBounds)
                    {
                        try
                        {
                            Extents3d ext = ent.GeometricExtents;
                            if (ext.MaxPoint.X < bMinX || ext.MinPoint.X > bMaxX || ext.MaxPoint.Y < bMinY || ext.MinPoint.Y > bMaxY)
                            {
                                continue;
                            }
                        }
                        catch
                        {
                            continue;
                        }
                    }

                    totalMatched++;
                    if (totalMatched <= offset) continue;
                    if (matched.Count < limit)
                    {
                        matched.Add(DescribeEntity(ent, tr));
                    }
                }
                tr.Commit();
            }

            return new Dictionary<string, object>
            {
                { "totalMatched", totalMatched },
                { "offset", offset },
                { "returnedCount", matched.Count },
                { "entities", matched }
            };
        }

        public static Dictionary<string, object> GetSelection(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            Editor ed = doc.Editor;
            int limit = Math.Min(1000, Math.Max(1, JsonHelper.GetInt(p, "limit", 200)));

            PromptSelectionResult selRes = ed.SelectImplied();
            List<object> items = new List<object>();
            int total = 0;

            if (selRes.Status == PromptStatus.OK && selRes.Value != null)
            {
                ObjectId[] ids = selRes.Value.GetObjectIds();
                total = ids.Length;
                using (DocumentLock dl = doc.LockDocument())
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    int take = Math.Min(ids.Length, limit);
                    for (int i = 0; i < take; i++)
                    {
                        AcadEntity ent = tr.GetObject(ids[i], OpenMode.ForRead) as AcadEntity;
                        if (ent != null)
                        {
                            items.Add(DescribeEntity(ent, tr));
                        }
                    }
                    tr.Commit();
                }
            }

            return new Dictionary<string, object>
            {
                { "selectedCount", total },
                { "returnedCount", items.Count },
                { "entities", items }
            };
        }

        public static Dictionary<string, object> DrawEntities(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            List<object> specs = JsonHelper.GetList(p, "entities");
            if (specs == null || specs.Count == 0)
            {
                throw new ArgumentException("Parameter 'entities' must be a non-empty array.");
            }
            bool autoCreateLayers = JsonHelper.GetBool(p, "autoCreateLayers", true);
            string defaultLayer = JsonHelper.GetString(p, "defaultLayer", null);

            List<object> created = new List<object>();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                for (int i = 0; i < specs.Count; i++)
                {
                    Dictionary<string, object> spec = specs[i] as Dictionary<string, object>;
                    if (spec == null)
                    {
                        throw new ArgumentException(string.Format("Entity at index {0} must be an object.", i));
                    }

                    string kind = JsonHelper.RequireString(spec, "type").Trim().ToLowerInvariant();
                    string layer = JsonHelper.GetString(spec, "layer", defaultLayer);
                    int? colorIndex = spec.ContainsKey("colorIndex") && spec["colorIndex"] != null
                        ? (int?)JsonHelper.GetInt(spec, "colorIndex", 256)
                        : null;

                    ObjectId targetLayerId = ObjectId.Null;
                    if (!string.IsNullOrWhiteSpace(layer))
                    {
                        if (autoCreateLayers)
                        {
                            targetLayerId = EnsureLayer(db, tr, layer, colorIndex.HasValue ? colorIndex.Value : 7);
                        }
                        else
                        {
                            LayerTable lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                            if (lt.Has(layer)) targetLayerId = lt[layer];
                        }
                    }

                    AcadEntity ent = null;
                    if (kind == "line")
                    {
                        Point3d start = JsonHelper.ParsePoint3d(spec["start"], 0.0);
                        Point3d end = JsonHelper.ParsePoint3d(spec["end"], 0.0);
                        ent = new Line(start, end);
                    }
                    else if (kind == "polyline" || kind == "lwpolyline")
                    {
                        List<object> pts = JsonHelper.GetList(spec, "points");
                        if (pts == null || pts.Count < 2) throw new ArgumentException("Polyline requires at least 2 points.");
                        Polyline pl = new Polyline();
                        pl.Elevation = JsonHelper.GetDouble(spec, "elevation", 0.0);
                        double globalWidth = JsonHelper.GetDouble(spec, "width", 0.0);
                        for (int vi = 0; vi < pts.Count; vi++)
                        {
                            Point2d pt2 = JsonHelper.ParsePoint2d(pts[vi]);
                            double bulge = 0.0;
                            Dictionary<string, object> ptDict = pts[vi] as Dictionary<string, object>;
                            if (ptDict != null) bulge = JsonHelper.GetDouble(ptDict, "bulge", 0.0);
                            pl.AddVertexAt(vi, pt2, bulge, globalWidth, globalWidth);
                        }
                        pl.Closed = JsonHelper.GetBool(spec, "closed", false);
                        ent = pl;
                    }
                    else if (kind == "polyline3d" || kind == "3dpolyline")
                    {
                        List<object> pts = JsonHelper.GetList(spec, "points");
                        if (pts == null || pts.Count < 2) throw new ArgumentException("Polyline3d requires at least 2 points.");
                        Point3dCollection p3c = new Point3dCollection();
                        foreach (object item in pts)
                        {
                            p3c.Add(JsonHelper.ParsePoint3d(item, 0.0));
                        }
                        Polyline3d pl3 = new Polyline3d(Poly3dType.SimplePoly, p3c, JsonHelper.GetBool(spec, "closed", false));
                        ent = pl3;
                    }
                    else if (kind == "circle")
                    {
                        Point3d center = JsonHelper.ParsePoint3d(spec["center"], 0.0);
                        double radius = JsonHelper.GetDouble(spec, "radius", 1.0);
                        ent = new Circle(center, Vector3d.ZAxis, radius);
                    }
                    else if (kind == "arc")
                    {
                        Point3d center = JsonHelper.ParsePoint3d(spec["center"], 0.0);
                        double radius = JsonHelper.GetDouble(spec, "radius", 1.0);
                        double startDeg = JsonHelper.GetDouble(spec, "startAngleDeg", 0.0);
                        double endDeg = JsonHelper.GetDouble(spec, "endAngleDeg", 90.0);
                        ent = new Arc(center, radius, startDeg * Math.PI / 180.0, endDeg * Math.PI / 180.0);
                    }
                    else if (kind == "point")
                    {
                        Point3d pos = JsonHelper.ParsePoint3d(spec["position"], 0.0);
                        ent = new DBPoint(pos);
                    }
                    else if (kind == "text")
                    {
                        Point3d pos = JsonHelper.ParsePoint3d(spec["position"], 0.0);
                        string content = JsonHelper.RequireString(spec, "content");
                        DBText txt = new DBText();
                        txt.Position = pos;
                        txt.TextString = content;
                        txt.Height = JsonHelper.GetDouble(spec, "height", 2.5);
                        txt.Rotation = JsonHelper.GetDouble(spec, "rotationDeg", 0.0) * Math.PI / 180.0;
                        ent = txt;
                    }
                    else if (kind == "mtext")
                    {
                        Point3d pos = JsonHelper.ParsePoint3d(spec["position"], 0.0);
                        string content = JsonHelper.RequireString(spec, "content");
                        MText mt = new MText();
                        mt.Location = pos;
                        mt.Contents = content;
                        mt.TextHeight = JsonHelper.GetDouble(spec, "height", 2.5);
                        mt.Rotation = JsonHelper.GetDouble(spec, "rotationDeg", 0.0) * Math.PI / 180.0;
                        double width = JsonHelper.GetDouble(spec, "width", 0.0);
                        if (width > 0) mt.Width = width;
                        ent = mt;
                    }
                    else if (kind == "block_insert")
                    {
                        string blockName = JsonHelper.RequireString(spec, "blockName");
                        if (!bt.Has(blockName))
                        {
                            throw new ArgumentException("Block definition not found: " + blockName);
                        }
                        Point3d pos = JsonHelper.ParsePoint3d(spec["position"], 0.0);
                        BlockReference br = new BlockReference(pos, bt[blockName]);
                        double scale = JsonHelper.GetDouble(spec, "scale", 1.0);
                        double sx = JsonHelper.GetDouble(spec, "scaleX", scale);
                        double sy = JsonHelper.GetDouble(spec, "scaleY", scale);
                        double sz = JsonHelper.GetDouble(spec, "scaleZ", scale);
                        br.ScaleFactors = new Scale3d(sx, sy, sz);
                        br.Rotation = JsonHelper.GetDouble(spec, "rotationDeg", 0.0) * Math.PI / 180.0;
                        ent = br;
                    }
                    else
                    {
                        throw new ArgumentException("Unsupported entity type: " + kind);
                    }

                    ent.SetDatabaseDefaults(db);
                    ObjectId newId = ms.AppendEntity(ent);
                    tr.AddNewlyCreatedDBObject(ent, true);

                    if (!targetLayerId.IsNull)
                    {
                        ent.LayerId = targetLayerId;
                    }
                    if (colorIndex.HasValue && colorIndex.Value >= 0 && colorIndex.Value <= 256)
                    {
                        ent.ColorIndex = colorIndex.Value;
                    }

                    created.Add(new Dictionary<string, object>
                    {
                        { "index", i },
                        { "type", ent.GetType().Name },
                        { "handle", ent.Handle.ToString() },
                        { "layer", ent.Layer }
                    });
                }

                tr.Commit();
                doc.Editor.UpdateScreen();
            }

            return new Dictionary<string, object>
            {
                { "createdCount", created.Count },
                { "created", created }
            };
        }

        public static Dictionary<string, object> ModifyEntities(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            List<string> handles = JsonHelper.GetStringList(p, "handles");
            if (handles == null || handles.Count == 0)
            {
                throw new ArgumentException("Parameter 'handles' must be a non-empty array of hex handle strings.");
            }

            bool deleteFlag = JsonHelper.GetBool(p, "delete", false);
            string targetLayer = JsonHelper.GetString(p, "layer", null);
            int? colorIndex = p.ContainsKey("colorIndex") && p["colorIndex"] != null ? (int?)JsonHelper.GetInt(p, "colorIndex", 256) : null;
            string newText = JsonHelper.GetString(p, "textContent", null);
            Dictionary<string, object> moveDict = JsonHelper.GetDict(p, "move");

            int modifiedCount = 0;
            List<string> notFound = new List<string>();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                if (!string.IsNullOrWhiteSpace(targetLayer))
                {
                    EnsureLayer(db, tr, targetLayer, 7);
                }

                Matrix3d moveMatrix = Matrix3d.Identity;
                bool hasMove = false;
                if (moveDict != null)
                {
                    double dx = JsonHelper.GetDouble(moveDict, "dx", 0.0);
                    double dy = JsonHelper.GetDouble(moveDict, "dy", 0.0);
                    double dz = JsonHelper.GetDouble(moveDict, "dz", 0.0);
                    moveMatrix = Matrix3d.Displacement(new Vector3d(dx, dy, dz));
                    hasMove = true;
                }

                foreach (string h in handles)
                {
                    ObjectId id;
                    if (!JsonHelper.TryParseHandle(db, h, out id))
                    {
                        notFound.Add(h);
                        continue;
                    }
                    AcadEntity ent = tr.GetObject(id, OpenMode.ForWrite) as AcadEntity;
                    if (ent == null)
                    {
                        notFound.Add(h);
                        continue;
                    }

                    if (deleteFlag)
                    {
                        ent.Erase();
                        modifiedCount++;
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(targetLayer))
                    {
                        ent.Layer = targetLayer;
                    }
                    if (colorIndex.HasValue && colorIndex.Value >= 0 && colorIndex.Value <= 256)
                    {
                        ent.ColorIndex = colorIndex.Value;
                    }
                    if (hasMove)
                    {
                        ent.TransformBy(moveMatrix);
                    }
                    if (newText != null)
                    {
                        DBText dt = ent as DBText;
                        MText mt = ent as MText;
                        if (dt != null) dt.TextString = newText;
                        else if (mt != null) mt.Contents = newText;
                    }
                    modifiedCount++;
                }

                tr.Commit();
                doc.Editor.UpdateScreen();
            }

            return new Dictionary<string, object>
            {
                { "modifiedCount", modifiedCount },
                { "deleted", deleteFlag },
                { "notFound", notFound }
            };
        }

        public static Dictionary<string, object> ImportPointsCsv(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;
            List<object> inlinePts = JsonHelper.GetList(p, "points");
            string csvPath = JsonHelper.GetString(p, "csvPath", "");
            string format = JsonHelper.GetString(p, "format", "PENZD").Trim().ToUpperInvariant();
            string delimiterStr = JsonHelper.GetString(p, "delimiter", ",");
            char delimiter = string.IsNullOrEmpty(delimiterStr) ? ',' : delimiterStr[0];
            bool skipHeader = JsonHelper.GetBool(p, "skipHeader", false);
            string coordOrder = JsonHelper.GetString(p, "coordinateOrder", "EN").Trim().ToUpperInvariant();
            string pointsLayer = JsonHelper.GetString(p, "pointsLayer", "SURV-PTS");
            string labelsLayer = JsonHelper.GetString(p, "labelsLayer", "SURV-LBL");
            bool createLabels = JsonHelper.GetBool(p, "createLabels", true);
            double textHeight = Math.Max(0.01, JsonHelper.GetDouble(p, "textHeight", 1.5));
            int pointColor = JsonHelper.GetInt(p, "pointColorIndex", 1);
            int labelColor = JsonHelper.GetInt(p, "labelColorIndex", 7);

            List<string> warnings = new List<string>();
            List<Dictionary<string, object>> parsedPoints = new List<Dictionary<string, object>>();

            if (inlinePts != null && inlinePts.Count > 0)
            {
                foreach (object item in inlinePts)
                {
                    Dictionary<string, object> d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    double x = JsonHelper.GetDouble(d, "x", 0.0);
                    double y = JsonHelper.GetDouble(d, "y", 0.0);
                    double z = JsonHelper.GetDouble(d, "z", 0.0);
                    int pnum = JsonHelper.GetInt(d, "pointNumber", parsedPoints.Count + 1);
                    string desc = JsonHelper.GetString(d, "rawDescription", "");
                    parsedPoints.Add(new Dictionary<string, object>
                    {
                        { "x", x }, { "y", y }, { "z", z },
                        { "pointNumber", pnum }, { "rawDescription", desc }
                    });
                }
            }
            else if (!string.IsNullOrWhiteSpace(csvPath))
            {
                string fullPath = Path.GetFullPath(csvPath);
                if (!File.Exists(fullPath))
                {
                    throw new FileNotFoundException("CSV point file not found: " + fullPath, fullPath);
                }
                string[] lines = File.ReadAllLines(fullPath, Encoding.UTF8);
                int startIdx = skipHeader ? 1 : 0;
                for (int i = startIdx; i < lines.Length; i++)
                {
                    string rawLine = lines[i].Trim();
                    if (string.IsNullOrEmpty(rawLine) || rawLine.StartsWith("#")) continue;
                    string[] cols = rawLine.Split(delimiter);
                    int pIdx = -1, xIdx = -1, yIdx = -1, zIdx = -1, dIdx = -1;
                    if (format == "PENZD") { pIdx = 0; xIdx = 1; yIdx = 2; zIdx = 3; dIdx = 4; }
                    else if (format == "PNEZD") { pIdx = 0; yIdx = 1; xIdx = 2; zIdx = 3; dIdx = 4; }
                    else if (format == "ENZD") { xIdx = 0; yIdx = 1; zIdx = 2; dIdx = 3; }
                    else if (format == "NEZD") { yIdx = 0; xIdx = 1; zIdx = 2; dIdx = 3; }
                    else if (format == "ENZ") { xIdx = 0; yIdx = 1; zIdx = 2; }
                    else if (format == "NEZ") { yIdx = 0; xIdx = 1; zIdx = 2; }
                    else if (format == "XYZD") { xIdx = 0; yIdx = 1; zIdx = 2; dIdx = 3; }
                    else if (format == "XYZ") { xIdx = 0; yIdx = 1; zIdx = 2; }
                    else { throw new ArgumentException("Unsupported CSV format: " + format); }

                    int minCols = Math.Max(xIdx, Math.Max(yIdx, zIdx)) + 1;
                    if (cols.Length < minCols)
                    {
                        warnings.Add(string.Format("Skipped line {0}: expected >= {1} columns.", i + 1, minCols));
                        continue;
                    }
                    double x, y, z;
                    if (!double.TryParse(cols[xIdx].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x) ||
                        !double.TryParse(cols[yIdx].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y) ||
                        !double.TryParse(cols[zIdx].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out z))
                    {
                        warnings.Add(string.Format("Skipped line {0}: invalid numeric coordinate.", i + 1));
                        continue;
                    }
                    if (coordOrder == "NE" && (format == "PENZD" || format == "ENZD" || format == "ENZ" || format == "XYZD" || format == "XYZ"))
                    {
                        double tmp = x; x = y; y = tmp;
                    }
                    int pnum = parsedPoints.Count + 1;
                    if (pIdx >= 0 && cols.Length > pIdx)
                    {
                        int parsedNum;
                        if (int.TryParse(cols[pIdx].Trim(), out parsedNum)) pnum = parsedNum;
                    }
                    string desc = (dIdx >= 0 && cols.Length > dIdx) ? cols[dIdx].Trim() : "";
                    parsedPoints.Add(new Dictionary<string, object>
                    {
                        { "x", x }, { "y", y }, { "z", z },
                        { "pointNumber", pnum }, { "rawDescription", desc }
                    });
                }
            }
            else
            {
                throw new ArgumentException("Provide either 'points' (non-empty array) or 'csvPath'.");
            }

            if (parsedPoints.Count == 0)
            {
                throw new InvalidOperationException("No valid points were parsed to import.");
            }

            int createdPoints = 0;
            int createdLabels = 0;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId ptsLayerId = EnsureLayer(db, tr, pointsLayer, pointColor);
                ObjectId lblLayerId = createLabels ? EnsureLayer(db, tr, labelsLayer, labelColor) : ObjectId.Null;

                foreach (Dictionary<string, object> pt in parsedPoints)
                {
                    double x = JsonHelper.GetDouble(pt, "x", 0.0);
                    double y = JsonHelper.GetDouble(pt, "y", 0.0);
                    double z = JsonHelper.GetDouble(pt, "z", 0.0);
                    int pnum = JsonHelper.GetInt(pt, "pointNumber", 0);
                    string desc = JsonHelper.GetString(pt, "rawDescription", "");

                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;

                    DBPoint dbPt = new DBPoint(new Point3d(x, y, z));
                    dbPt.SetDatabaseDefaults(db);
                    dbPt.LayerId = ptsLayerId;
                    dbPt.ColorIndex = pointColor;
                    ms.AppendEntity(dbPt);
                    tr.AddNewlyCreatedDBObject(dbPt, true);
                    createdPoints++;

                    if (createLabels)
                    {
                        string labelText = string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            string.IsNullOrEmpty(desc) ? "P{0} ({1:0.000})" : "P{0} ({1:0.000}) {2}",
                            pnum, z, desc);
                        DBText txt = new DBText();
                        txt.SetDatabaseDefaults(db);
                        txt.Position = new Point3d(x + textHeight * 0.6, y + textHeight * 0.3, z);
                        txt.TextString = labelText;
                        txt.Height = textHeight;
                        txt.LayerId = lblLayerId;
                        txt.ColorIndex = labelColor;
                        ms.AppendEntity(txt);
                        tr.AddNewlyCreatedDBObject(txt, true);
                        createdLabels++;
                    }
                }

                tr.Commit();
                doc.Editor.UpdateScreen();
            }

            return new Dictionary<string, object>
            {
                { "createdPoints", createdPoints },
                { "createdLabels", createdLabels },
                { "pointsLayer", pointsLayer },
                { "labelsLayer", createLabels ? labelsLayer : "" },
                { "bounds", new Dictionary<string, object>
                    {
                        { "minX", JsonHelper.SafeDouble(minX) },
                        { "minY", JsonHelper.SafeDouble(minY) },
                        { "maxX", JsonHelper.SafeDouble(maxX) },
                        { "maxY", JsonHelper.SafeDouble(maxY) }
                    }
                },
                { "warnings", warnings }
            };
        }

        public static Dictionary<string, object> MeasureGeometry(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            Database db = doc.Database;

            List<string> handlesFilter = JsonHelper.GetStringList(p, "handles");
            HashSet<string> handleSet = null;
            if (handlesFilter != null && handlesFilter.Count > 0)
            {
                handleSet = new HashSet<string>(handlesFilter, StringComparer.OrdinalIgnoreCase);
            }
            List<string> typeFilter = JsonHelper.GetStringList(p, "entityTypes");
            HashSet<string> typeSet = null;
            if (typeFilter != null && typeFilter.Count > 0)
            {
                typeSet = new HashSet<string>(typeFilter, StringComparer.OrdinalIgnoreCase);
            }
            string layerFilter = JsonHelper.GetString(p, "layer", null);
            Dictionary<string, object> boundsDict = JsonHelper.GetDict(p, "bounds");
            bool hasBoundsFilter = boundsDict != null;
            double bMinX = hasBoundsFilter ? JsonHelper.GetDouble(boundsDict, "minX", double.MinValue) : 0.0;
            double bMinY = hasBoundsFilter ? JsonHelper.GetDouble(boundsDict, "minY", double.MinValue) : 0.0;
            double bMaxX = hasBoundsFilter ? JsonHelper.GetDouble(boundsDict, "maxX", double.MaxValue) : 0.0;
            double bMaxY = hasBoundsFilter ? JsonHelper.GetDouble(boundsDict, "maxY", double.MaxValue) : 0.0;

            int matchedCount = 0;
            double totalLength = 0.0;
            double totalArea = 0.0;
            bool hasExtents = false;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            Dictionary<string, int> countByType = new Dictionary<string, int>();

            using (DocumentLock dl = doc.LockDocument())
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                foreach (ObjectId entId in ms)
                {
                    if (entId.IsErased) continue;
                    AcadEntity ent = tr.GetObject(entId, OpenMode.ForRead) as AcadEntity;
                    if (ent == null) continue;

                    if (handleSet != null && !handleSet.Contains(ent.Handle.ToString())) continue;
                    if (!string.IsNullOrEmpty(layerFilter) && !string.Equals(ent.Layer, layerFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    string clsName = ent.GetType().Name;
                    string dxfName = ent.GetRXClass() != null ? ent.GetRXClass().DxfName : "";
                    if (typeSet != null && !typeSet.Contains(clsName) && !typeSet.Contains(dxfName)) continue;

                    if (hasBoundsFilter)
                    {
                        try
                        {
                            Extents3d extF = ent.GeometricExtents;
                            if (extF.MaxPoint.X < bMinX || extF.MinPoint.X > bMaxX || extF.MaxPoint.Y < bMinY || extF.MinPoint.Y > bMaxY) continue;
                        }
                        catch { continue; }
                    }

                    matchedCount++;
                    int prev;
                    countByType.TryGetValue(clsName, out prev);
                    countByType[clsName] = prev + 1;

                    Line ln = ent as Line;
                    if (ln != null) totalLength += ln.Length;
                    else if (ent is Polyline)
                    {
                        Polyline pl = (Polyline)ent;
                        totalLength += pl.Length;
                        if (pl.Closed) { try { totalArea += Math.Abs(pl.Area); } catch { } }
                    }
                    else if (ent is Polyline3d)
                    {
                        try { totalLength += ((Polyline3d)ent).Length; } catch { }
                    }
                    else if (ent is Circle)
                    {
                        Circle c = (Circle)ent;
                        totalLength += c.Circumference;
                        totalArea += c.Area;
                    }
                    else if (ent is Arc)
                    {
                        totalLength += ((Arc)ent).Length;
                    }
                    else if (ent is Hatch)
                    {
                        try { totalArea += Math.Abs(((Hatch)ent).Area); } catch { }
                    }
                    else if (ent is Autodesk.AutoCAD.DatabaseServices.Region)
                    {
                        Autodesk.AutoCAD.DatabaseServices.Region r = (Autodesk.AutoCAD.DatabaseServices.Region)ent;
                        try { totalArea += Math.Abs(r.Area); } catch { }
                        try { totalLength += r.Perimeter; } catch { }
                    }

                    try
                    {
                        Extents3d ext = ent.GeometricExtents;
                        hasExtents = true;
                        if (ext.MinPoint.X < minX) minX = ext.MinPoint.X;
                        if (ext.MinPoint.Y < minY) minY = ext.MinPoint.Y;
                        if (ext.MaxPoint.X > maxX) maxX = ext.MaxPoint.X;
                        if (ext.MaxPoint.Y > maxY) maxY = ext.MaxPoint.Y;
                    }
                    catch { }
                }
                tr.Commit();
            }

            Dictionary<string, object> countObj = new Dictionary<string, object>();
            foreach (KeyValuePair<string, int> kv in countByType) countObj[kv.Key] = kv.Value;

            return new Dictionary<string, object>
            {
                { "matchedCount", matchedCount },
                { "totalLength", JsonHelper.SafeDouble(totalLength) },
                { "totalArea", JsonHelper.SafeDouble(totalArea) },
                { "countByType", countObj },
                { "bounds", hasExtents ? new Dictionary<string, object>
                    {
                        { "minX", JsonHelper.SafeDouble(minX) },
                        { "minY", JsonHelper.SafeDouble(minY) },
                        { "maxX", JsonHelper.SafeDouble(maxX) },
                        { "maxY", JsonHelper.SafeDouble(maxY) }
                    } : null
                }
            };
        }

        public static Dictionary<string, object> SendCommand(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            string command = JsonHelper.RequireString(p, "command");
            bool echo = JsonHelper.GetBool(p, "echo", true);
            bool appendSpace = JsonHelper.GetBool(p, "appendNewline", true);
            string payload = appendSpace && !command.EndsWith(" ") && !command.EndsWith("\n") ? command + "\n" : command;

            doc.SendStringToExecute(payload, true, false, echo);
            return new Dictionary<string, object>
            {
                { "sent", true },
                { "command", payload }
            };
        }

        public static Dictionary<string, object> ExportViewImage(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            int width = Math.Min(3840, Math.Max(320, JsonHelper.GetInt(p, "width", 1280)));
            int height = Math.Min(2160, Math.Max(240, JsonHelper.GetInt(p, "height", 720)));
            string outputPath = JsonHelper.GetString(p, "outputPath", "");

            if (string.IsNullOrWhiteSpace(outputPath))
            {
                outputPath = Path.Combine(Path.GetTempPath(), string.Format("acad_view_{0}.png", DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")));
            }
            else
            {
                outputPath = Path.GetFullPath(outputPath);
                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
            }

            using (Bitmap bmp = DocumentExtension.CapturePreviewImage(doc, (uint)width, (uint)height))
            {
                if (bmp == null)
                {
                    throw new InvalidOperationException("AutoCAD CapturePreviewImage returned null.");
                }
                bmp.Save(outputPath, ImageFormat.Png);
            }

            FileInfo fi = new FileInfo(outputPath);
            return new Dictionary<string, object>
            {
                { "saved", true },
                { "outputPath", outputPath },
                { "width", width },
                { "height", height },
                { "fileSizeBytes", fi.Exists ? fi.Length : 0 }
            };
        }

        public static Dictionary<string, object> PrepareAndLaunchLisp(Dictionary<string, object> p)
        {
            Document doc = RequireActiveDocument();
            string expression = JsonHelper.GetString(p, "expression", "");
            string filePath = JsonHelper.GetString(p, "filePath", "");
            if (string.IsNullOrWhiteSpace(expression) && string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("Provide either 'expression' (AutoLISP code) or 'filePath' (.lsp file path).");
            }

            string token = Guid.NewGuid().ToString("N");
            string tempDir = Path.GetTempPath();
            string wrapperFile = Path.Combine(tempDir, "acad_mcp_lisp_" + token + ".lsp");
            string outFile = Path.Combine(tempDir, "acad_mcp_lisp_" + token + ".out");
            string doneFile = Path.Combine(tempDir, "acad_mcp_lisp_" + token + ".done");

            string lispOutPath = EscapeLispString(outFile.Replace('\\', '/'));
            string lispDonePath = EscapeLispString(doneFile.Replace('\\', '/'));

            StringBuilder body = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                string fullLsp = Path.GetFullPath(filePath);
                if (!File.Exists(fullLsp))
                {
                    throw new FileNotFoundException("LISP file not found: " + fullLsp, fullLsp);
                }
                body.AppendFormat("(load \"{0}\")\n", EscapeLispString(fullLsp.Replace('\\', '/')));
            }
            if (!string.IsNullOrWhiteSpace(expression))
            {
                body.AppendLine(expression);
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("(vl-load-com)");
            sb.AppendLine("(defun _acad_mcp_exec_once ( / res f fd)");
            sb.AppendLine("  (setq res (vl-catch-all-apply (function (lambda ()");
            sb.AppendLine(body.ToString());
            sb.AppendLine("  ))))");
            sb.AppendFormat("  (setq f (open \"{0}\" \"w\"))\n", lispOutPath);
            sb.AppendLine("  (if f (progn");
            sb.AppendLine("    (if (vl-catch-all-error-p res)");
            sb.AppendLine("      (progn (write-line \"ERROR\" f) (write-line (vl-catch-all-error-message res) f))");
            sb.AppendLine("      (progn (write-line \"OK\" f) (write-line (vl-prin1-to-string res) f))");
            sb.AppendLine("    )");
            sb.AppendLine("    (close f)");
            sb.AppendLine("  ))");
            sb.AppendFormat("  (setq fd (open \"{0}\" \"w\"))\n", lispDonePath);
            sb.AppendLine("  (if fd (progn (write-line \"done\" fd) (close fd)))");
            sb.AppendLine("  (princ)");
            sb.AppendLine(")");
            sb.AppendLine("(_acad_mcp_exec_once)");

            File.WriteAllText(wrapperFile, sb.ToString(), new UTF8Encoding(false));

            string cmd = string.Format("(load \"{0}\") ", EscapeLispString(wrapperFile.Replace('\\', '/')));
            doc.SendStringToExecute(cmd, true, false, false);

            return new Dictionary<string, object>
            {
                { "wrapperFile", wrapperFile },
                { "outFile", outFile },
                { "doneFile", doneFile }
            };
        }

        private static string EscapeLispString(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
