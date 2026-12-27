using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services
{
    public class ProjectService
    {
        private static string LastProjectFile =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "WifiSignalOptimizer", "lastproject.txt");

        public static void SaveLastProjectPath(string path)
        {
            try
            {
                var dir = Path.GetDirectoryName(LastProjectFile)!;
                Directory.CreateDirectory(dir);
                File.WriteAllText(LastProjectFile, path);
            }
            catch { /* non-critical */ }
        }

        public static string? GetLastProjectPath()
        {
            try
            {
                if (!File.Exists(LastProjectFile)) return null;
                var path = File.ReadAllText(LastProjectFile).Trim();
                return File.Exists(path) ? path : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// result of reading a project file: the data, the restored sketch and whether the file used
        /// the old format (just a list of survey points, before the full ProjectData existed).
        /// </summary>
        private sealed record ParsedProject(ProjectData Data, StrokeCollection? Strokes, bool IsLegacy);

        /// <summary>
        /// parses a project file in either format. the root token decides the format:
        ///   object -> full ProjectData, array -> old List&lt;SurveyPoint&gt;.
        /// before v2.6 the file was always deserialized as ProjectData first, which throws on an
        /// array, so the old-format fallback was never reached and those files failed to load.
        /// returns null when the file contains no usable data.
        /// </summary>
        private static ParsedProject? ParseProjectJson(string jsonString)
        {
            using var doc = JsonDocument.Parse(jsonString);

            // 1. old format: just the survey points
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var oldPoints = doc.RootElement.Deserialize<List<SurveyPoint>>();
                if (oldPoints == null || oldPoints.Count == 0) return null;
                return new ParsedProject(new ProjectData
                {
                    SurveyPoints   = oldPoints,
                    MapElements    = [],
                    PixelsPerMeter = 50.0,
                    IsCalibrated   = false
                }, null, IsLegacy: true);
            }

            // 2. full project
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var projectData = doc.RootElement.Deserialize<ProjectData>();
            if (projectData == null) return null;

            // 3. reconstruct the StrokeCollection from the ISF Base64
            StrokeCollection? strokes = null;
            if (!string.IsNullOrEmpty(projectData.SketchIsfBase64))
            {
                try
                {
                    byte[] isfBytes = Convert.FromBase64String(projectData.SketchIsfBase64);
                    using var ms = new MemoryStream(isfBytes);
                    strokes = new StrokeCollection(ms);
                }
                catch { /* corrupt ISF, continue without the sketch */ }
            }

            return new ParsedProject(projectData, strokes, IsLegacy: false);
        }

        /// <summary>
        /// loads a project directly from a known path without showing the open dialog.
        /// </summary>
        public (ProjectData? data, StrokeCollection? strokes) LoadProjectFromPath(string filePath)
        {
            try
            {
                var parsed = ParseProjectJson(File.ReadAllText(filePath));
                if (parsed != null)
                {
                    SaveLastProjectPath(filePath);
                    return (parsed.Data, parsed.Strokes);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la încărcare: {ex.Message}", "Eroare",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            return (null, null);
        }

        /// <summary>
        /// saves the complete project: points, obstacles, calibration, vector sketch and PNG.
        /// </summary>
        public void SaveProject(
            List<SurveyPoint> points,
            List<MapElement> mapElements,
            double pixelsPerMeter,
            bool isCalibrated,
            StrokeCollection? sketchStrokes = null,
            BitmapSource? sketchPng = null,
            string? selectedSsid = null,
            WifiBand? selectedBand = null,
            List<OptimizationZone>? zones = null,
            List<CandidateSpot>? candidateSpots = null)
        {
            var saveDialog = new SaveFileDialog
            {
                Filter = "WiFi Survey Project (*.json)|*.json",
                FileName = $"Survey_{DateTime.Now:yyyyMMdd_HHmm}"
            };

            if (saveDialog.ShowDialog() != true) return;

            try
            {
                // serialize the vector sketch ISF to Base64
                string? isfBase64 = null;
                if (sketchStrokes != null && sketchStrokes.Count > 0)
                {
                    using var ms = new MemoryStream();
                    sketchStrokes.Save(ms);
                    isfBase64 = Convert.ToBase64String(ms.ToArray());
                }

                // serialize the sketch PNG to Base64
                string? pngBase64 = null;
                if (sketchPng != null)
                {
                    using var ms = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(sketchPng));
                    encoder.Save(ms);
                    pngBase64 = Convert.ToBase64String(ms.ToArray());
                }

                var projectData = new ProjectData
                {
                    SurveyPoints = points,
                    MapElements = mapElements,
                    PixelsPerMeter = pixelsPerMeter,
                    IsCalibrated = isCalibrated,
                    SketchIsfBase64 = isfBase64,
                    SketchPngBase64 = pngBase64,
                    SelectedSsid = selectedSsid,
                    SelectedBand = selectedBand,
                    Zones = zones ?? [],
                    CandidateSpots = candidateSpots ?? []
                };

                var options = new JsonSerializerOptions { WriteIndented = true };
                string jsonString = JsonSerializer.Serialize(projectData, options);
                File.WriteAllText(saveDialog.FileName, jsonString);
                SaveLastProjectPath(saveDialog.FileName);

                // detailed message with what was saved
                var parts = new List<string> { $"{points.Count} puncte WiFi" };
                if (mapElements.Count > 0) parts.Add($"{mapElements.Count} obstacole");
                if (pngBase64 != null) parts.Add("planul casei");
                if (isfBase64 != null) parts.Add("schiță vectorială");
                if (isCalibrated) parts.Add($"calibrare ({pixelsPerMeter:F1} px/m)");

                MessageBox.Show(
                    $"Proiect salvat cu succes!\n\nConținut: {string.Join(", ", parts)}.",
                    "Salvare Completă", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la salvare: {ex.Message}", "Eroare",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// loads the complete project. also supports the old format (backward compatibility).
        /// returns ProjectData and, optionally, a reconstructed StrokeCollection.
        /// </summary>
        public (ProjectData? data, StrokeCollection? strokes) LoadProject()
        {
            var openDialog = new OpenFileDialog
            {
                Filter = "WiFi Survey Project (*.json)|*.json"
            };

            if (openDialog.ShowDialog() != true) return (null, null);

            try
            {
                var parsed = ParseProjectJson(File.ReadAllText(openDialog.FileName));
                if (parsed == null) return (null, null);

                if (parsed.IsLegacy)
                {
                    MessageBox.Show(
                        $"Am încărcat {parsed.Data.SurveyPoints.Count} puncte (format vechi, fără calibrare sau schiță).",
                        "Compatibilitate", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    var data  = parsed.Data;
                    var parts = new List<string> { $"{data.SurveyPoints?.Count ?? 0} puncte WiFi" };
                    if (data.MapElements?.Count > 0) parts.Add($"{data.MapElements.Count} obstacole");
                    if (parsed.Strokes != null) parts.Add("schiță vectorială");
                    if (data.IsCalibrated) parts.Add($"calibrare ({data.PixelsPerMeter:F1} px/m)");

                    MessageBox.Show(
                        $"Proiect încărcat!\n\nConținut: {string.Join(", ", parts)}.",
                        "Încărcare Completă", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                SaveLastProjectPath(openDialog.FileName);
                return (parsed.Data, parsed.Strokes);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Eroare la încărcare: {ex.Message}", "Eroare",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }

            return (null, null);
        }
    }
}
