using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCPCommandSet.Models.Common;
using RevitMCPCommandSet.Utils;
using RevitMCPSDK.API.Interfaces;
using LevelCreationInfo = RevitMCPCommandSet.Models.Architecture.LevelInfo;

namespace RevitMCPCommandSet.Services.Architecture
{
    /// <summary>
    /// Event handler for creating levels in Revit
    /// </summary>
    public class CreateLevelEventHandler : IExternalEventHandler, IWaitableExternalEventHandler
    {
        private UIApplication _uiApp;
        private UIDocument _uiDoc => _uiApp.ActiveUIDocument;
        private Document _doc => _uiDoc.Document;

        /// <summary>
        /// Event wait object for synchronization
        /// </summary>
        private readonly ManualResetEvent _resetEvent = new ManualResetEvent(false);

        /// <summary>
        /// Level creation data (input)
        /// </summary>
        public List<LevelCreationInfo> LevelData { get; private set; }

        /// <summary>
        /// Execution result (output)
        /// </summary>
        public AIResult<List<LevelResultInfo>> Result { get; private set; }

        /// <summary>
        /// Set the level creation parameters
        /// </summary>
        public void SetParameters(List<LevelCreationInfo> data)
        {
            LevelData = data;
            _resetEvent.Reset();
        }

        public void Execute(UIApplication uiapp)
        {
            _uiApp = uiapp;

            try
            {
                var createdLevels = new List<LevelResultInfo>();
                var warnings = new List<string>();
                // Elevations in and out follow the project wire unit (mm metric, decimal feet imperial).
                var units = WireUnits.Resolve(_doc);
                var unitsField = units.IsImperial ? "ft" : null;

                // Get all existing level names to check for duplicates
                var existingLevels = new FilteredElementCollector(_doc)
                    .OfClass(typeof(Level))
                    .Cast<Level>()
                    .ToList();

                HashSet<string> existingLevelNames = new HashSet<string>(
                    existingLevels.Select(l => l.Name),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var levelInfo in LevelData)
                {
                    using (Transaction tx = new Transaction(_doc, "Create Level"))
                    {
                        tx.Start();

                        try
                        {
                            // Check if level with same name already exists
                            if (existingLevelNames.Contains(levelInfo.Name))
                            {
                                // Find existing level and return its info
                                var existingLevel = existingLevels.FirstOrDefault(
                                    l => l.Name.Equals(levelInfo.Name, StringComparison.OrdinalIgnoreCase));

                                if (existingLevel != null)
                                {
                                    warnings.Add(units.IsImperial
                                        ? $"Level '{levelInfo.Name}' already exists at elevation {existingLevel.Elevation:0.###} ft"
                                        : $"Level '{levelInfo.Name}' already exists at elevation {existingLevel.Elevation * 304.8:F0}mm");

                                    createdLevels.Add(new LevelResultInfo
                                    {
                                        Id = existingLevel.Id.GetIntValue(),
                                        UniqueId = existingLevel.UniqueId,
                                        Name = existingLevel.Name,
                                        Elevation = units.IsImperial ? existingLevel.Elevation : existingLevel.Elevation * 304.8,
                                        Units = unitsField,
                                        AlreadyExisted = true
                                    });

                                    tx.RollBack();
                                    continue;
                                }
                            }

                            // Convert elevation from the wire unit to feet
                            double elevationInFeet = units.ToInternal(levelInfo.Elevation);

                            // Create the level
                            Level newLevel = Level.Create(_doc, elevationInFeet);

                            if (newLevel != null)
                            {
                                // Set the level name
                                if (!string.IsNullOrEmpty(levelInfo.Name))
                                {
                                    newLevel.Name = levelInfo.Name;
                                }

                                // Set building story parameter if specified
                                Parameter buildingStoryParam = newLevel.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY);
                                if (buildingStoryParam != null && !buildingStoryParam.IsReadOnly)
                                {
                                    buildingStoryParam.Set(levelInfo.IsBuildingStory ? 1 : 0);
                                }

                                // Resolve which plan views to create: planViews overrides the two flags
                                bool createFloor = levelInfo.CreateFloorPlan;
                                bool createCeiling = levelInfo.CreateCeilingPlan;
                                bool createStructural = false;
                                if (!string.IsNullOrWhiteSpace(levelInfo.PlanViews))
                                {
                                    switch (levelInfo.PlanViews.Trim().ToLowerInvariant())
                                    {
                                        case "floor": createFloor = true; createStructural = false; break;
                                        case "structural": createFloor = false; createStructural = true; break;
                                        case "both": createFloor = true; createStructural = true; break;
                                        case "none": createFloor = false; createStructural = false; break;
                                        default:
                                            throw new ArgumentException($"planViews must be floor, structural, both or none (got '{levelInfo.PlanViews}').");
                                    }
                                    createCeiling = false;
                                }

                                // Create floor plan view if requested
                                string floorPlanViewName = null;
                                if (createFloor)
                                {
                                    var floorPlanType = new FilteredElementCollector(_doc)
                                        .OfClass(typeof(ViewFamilyType))
                                        .Cast<ViewFamilyType>()
                                        .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.FloorPlan);

                                    if (floorPlanType != null)
                                    {
                                        var floorPlanView = ViewPlan.Create(_doc, floorPlanType.Id, newLevel.Id);
                                        if (floorPlanView != null)
                                        {
                                            floorPlanViewName = floorPlanView.Name;
                                        }
                                    }
                                    else
                                    {
                                        warnings.Add($"Could not find Floor Plan view family type for level '{levelInfo.Name}'");
                                    }
                                }

                                // Create ceiling plan view if requested
                                string ceilingPlanViewName = null;
                                if (createCeiling)
                                {
                                    var ceilingPlanType = new FilteredElementCollector(_doc)
                                        .OfClass(typeof(ViewFamilyType))
                                        .Cast<ViewFamilyType>()
                                        .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.CeilingPlan);

                                    if (ceilingPlanType != null)
                                    {
                                        var ceilingPlanView = ViewPlan.Create(_doc, ceilingPlanType.Id, newLevel.Id);
                                        if (ceilingPlanView != null)
                                        {
                                            ceilingPlanViewName = ceilingPlanView.Name;
                                        }
                                    }
                                    else
                                    {
                                        warnings.Add($"Could not find Ceiling Plan view family type for level '{levelInfo.Name}'");
                                    }
                                }

                                // Create structural plan view if requested
                                string structuralPlanViewName = null;
                                if (createStructural)
                                {
                                    var structuralPlanType = new FilteredElementCollector(_doc)
                                        .OfClass(typeof(ViewFamilyType))
                                        .Cast<ViewFamilyType>()
                                        .FirstOrDefault(vft => vft.ViewFamily == ViewFamily.StructuralPlan);

                                    if (structuralPlanType != null)
                                    {
                                        var structuralPlanView = ViewPlan.Create(_doc, structuralPlanType.Id, newLevel.Id);
                                        if (structuralPlanView != null)
                                        {
                                            structuralPlanViewName = structuralPlanView.Name;
                                        }
                                    }
                                    else
                                    {
                                        warnings.Add($"Could not find Structural Plan view family type for level '{levelInfo.Name}'");
                                    }
                                }

                                tx.Commit();

                                // Add to existing names set
                                existingLevelNames.Add(newLevel.Name);

                                createdLevels.Add(new LevelResultInfo
                                {
                                    Id = newLevel.Id.GetIntValue(),
                                    UniqueId = newLevel.UniqueId,
                                    Name = newLevel.Name,
                                    Elevation = levelInfo.Elevation,
                                    Units = unitsField,
                                    FloorPlanViewName = floorPlanViewName,
                                    CeilingPlanViewName = ceilingPlanViewName,
                                    StructuralPlanViewName = structuralPlanViewName,
                                    AlreadyExisted = false
                                });
                            }
                            else
                            {
                                tx.RollBack();
                                warnings.Add($"Failed to create level '{levelInfo.Name}'");
                            }
                        }
                        catch (Exception ex)
                        {
                            tx.RollBack();
                            warnings.Add($"Error creating level '{levelInfo.Name}': {ex.Message}");
                        }
                    }
                }

                string message;
                int newCount = createdLevels.Count(l => !l.AlreadyExisted);
                int existingCount = createdLevels.Count(l => l.AlreadyExisted);

                if (newCount > 0 && existingCount > 0)
                {
                    message = $"Created {newCount} new level(s), {existingCount} already existed";
                }
                else if (existingCount > 0)
                {
                    message = $"All {existingCount} level(s) already existed";
                }
                else
                {
                    message = $"Successfully created {newCount} level(s)";
                }

                if (warnings.Count > 0)
                {
                    message += "\n\n⚠ Warnings:\n  • " + string.Join("\n  • ", warnings);
                }

                Result = new AIResult<List<LevelResultInfo>>
                {
                    Success = true,
                    Message = message,
                    Response = createdLevels
                };
            }
            catch (Exception ex)
            {
                Result = new AIResult<List<LevelResultInfo>>
                {
                    Success = false,
                    Message = $"Error creating levels: {ex.Message}",
                };
            }
            finally
            {
                _resetEvent.Set(); // Signal that the operation is complete
            }
        }

        /// <summary>
        /// Wait for the operation to complete
        /// </summary>
        /// <param name="timeoutMilliseconds">Timeout in milliseconds</param>
        /// <returns>True if completed before timeout</returns>
        public bool WaitForCompletion(int timeoutMilliseconds = 10000)
        {
            _resetEvent.Reset();
        return _resetEvent.WaitOne(timeoutMilliseconds);
        }

        /// <summary>
        /// IExternalEventHandler.GetName implementation
        /// </summary>
        public string GetName()
        {
            return "Create Level";
        }
    }

    /// <summary>
    /// Result information for a created level
    /// </summary>
    public class LevelResultInfo
    {
        public int Id { get; set; }
        public string UniqueId { get; set; }
        public string Name { get; set; }
        /// <summary>Elevation in the wire unit (mm metric, decimal feet imperial).</summary>
        public double Elevation { get; set; }
        /// <summary>"ft" on imperial documents; omitted (mm) otherwise.</summary>
        [Newtonsoft.Json.JsonProperty("units", NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string Units { get; set; }
        public string FloorPlanViewName { get; set; }
        public string CeilingPlanViewName { get; set; }
        public string StructuralPlanViewName { get; set; }
        public bool AlreadyExisted { get; set; }
    }
}
