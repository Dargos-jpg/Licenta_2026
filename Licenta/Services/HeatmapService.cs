using System;
using System.Collections.Generic;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services
{
    public class HeatmapService
    {
        /// <summary>
        /// generates a WiFi heatmap using IDW + path loss + raycasting against obstacles and drawn walls.
        /// accepts HeatmapPoint (a simple X/Y/SignalStrength record) filtered per SSID.
        /// the per-pixel estimate comes from PropagationModel.EstimateIdw, the same function used
        /// by the dead zone overlay and the "Before" statistics (v2.2).
        /// </summary>
        public BitmapSource GenerateHeatmap(
            List<HeatmapPoint> points,
            List<MapElement> obstacles,
            StrokeCollection drawnWalls,
            int width, int height,
            double pixelsPerMeter,
            WifiBand band = WifiBand.Band24)
        {
            if (points == null || points.Count == 0 || width <= 0 || height <= 0)
                return null!;

            int stride = width * 4;
            byte[] pixels = new byte[height * stride];

            // IDW power 3.0, clearer contours, less of a "balloon" effect
            var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
            double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
            // per-band parameters: higher frequencies attenuate faster in air and through walls
            var profile = PropagationModel.ProfileFor(band);

            for (int y = 0; y < height; y += 2)
            {
                for (int x = 0; x < width; x += 2)
                {
                    double estimatedSignal = PropagationModel.EstimateIdw(
                        x, y, points, obstacles, wallSegments, ppm, profile);

                    Color color = GetColorFromSignal(estimatedSignal);

                    // smooth fade-out at the edges of the network
                    byte alpha = 210;
                    if (estimatedSignal < -80)
                    {
                        double fadeRatio = Math.Min(1.0, (-80 - estimatedSignal) / 10.0);
                        alpha = (byte)(210 * (1.0 - fadeRatio));
                    }

                    for (int dy = 0; dy < 2 && y + dy < height; dy++)
                        for (int dx = 0; dx < 2 && x + dx < width; dx++)
                        {
                            int idx = ((y + dy) * stride) + ((x + dx) * 4);
                            pixels[idx] = color.B;
                            pixels[idx + 1] = color.G;
                            pixels[idx + 2] = color.R;
                            pixels[idx + 3] = alpha;
                        }
                }
            }

            var bitmap = BitmapSource.Create(
                width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }

        // dead zone overlay

        /// <summary>
        /// generates an overlay that marks below-threshold signal areas with a semi-transparent red mask.
        /// layered over the normal heatmap, it visually highlights coverage "holes".
        /// </summary>
        public BitmapSource GenerateDeadZoneOverlay(
            List<HeatmapPoint> points,
            List<MapElement> obstacles,
            StrokeCollection drawnWalls,
            int width, int height,
            double pixelsPerMeter,
            double thresholdDbm = -75.0,
            WifiBand band = WifiBand.Band24)
        {
            if (points == null || points.Count == 0 || width <= 0 || height <= 0)
                return null!;

            var wallSegments = PropagationModel.ExtractWallSegments(drawnWalls);
            double ppm = PropagationModel.NormalizeScale(pixelsPerMeter);
            var profile = PropagationModel.ProfileFor(band);

            int stride = width * 4;
            byte[] pixels = new byte[height * stride];

            for (int y = 0; y < height; y += 2)
            for (int x = 0; x < width; x += 2)
            {
                double signal = PropagationModel.EstimateIdw(
                    x, y, points, obstacles, wallSegments, ppm, profile);

                if (signal < thresholdDbm)
                {
                    // intensity correlates with how far below the threshold the signal is: redder = weaker
                    double intensity = Math.Min(1.0, (thresholdDbm - signal) / 20.0);
                    byte alpha = (byte)(160 * intensity);

                    for (int dy = 0; dy < 2 && y + dy < height; dy++)
                    for (int dx = 0; dx < 2 && x + dx < width; dx++)
                    {
                        int idx = (y + dy) * stride + (x + dx) * 4;
                        pixels[idx]     = 0;    // B
                        pixels[idx + 1] = 0;    // G
                        pixels[idx + 2] = 200;  // R
                        pixels[idx + 3] = alpha;
                    }
                }
            }

            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bitmap.Freeze();
            return bitmap;
        }

        // color gradient: emerald green -> lime -> yellow -> red

        public static Color GetColorFromSignal(double signal)
        {
            // standard WiFi palette (Ekahau/NetSpot style)
            // -40 (green) -> -55 (yellow-green) -> -70 (yellow) -> -80 (orange) -> -90 (red)

            if (signal >= -40) return Color.FromRgb(0, 200, 0);
            if (signal <= -90) return Color.FromRgb(255, 0, 0);

            if (signal >= -55)
            {
                // green -> yellow-green (-40 ... -55)
                double t = (signal - (-55.0)) / 15.0;
                return Color.FromRgb((byte)(173 - (int)(173 * t)), (byte)(255 - (int)(55 * t)), 0);
            }
            if (signal >= -70)
            {
                // yellow-green -> yellow (-55 ... -70)
                double t = (signal - (-70.0)) / 15.0;
                return Color.FromRgb((byte)(255 - (int)(82 * t)), 255, 0);
            }
            if (signal >= -80)
            {
                // yellow -> orange (-70 ... -80)
                double t = (signal - (-80.0)) / 10.0;
                return Color.FromRgb(255, (byte)(165 + (int)(90 * t)), 0);
            }

            // orange -> red (-80 ... -90)
            double t2 = (signal - (-90.0)) / 10.0;
            return Color.FromRgb(255, (byte)(165 * t2), 0);
        }
    }
}
