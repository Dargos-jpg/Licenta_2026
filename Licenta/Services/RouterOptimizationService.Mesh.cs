using System.Windows;
using WifiSignalOptimizer.Models;

namespace WifiSignalOptimizer.Services;

/// <summary>
/// multi-node mesh planning (v2.5): where to put the main router and 1-3 satellites.
///
/// a single router position is a 2D search, solved exactly enough by the hierarchical grid.
/// with K nodes the search space is 2K-dimensional (≈ 200^K grid combinations), so a full grid
/// is no longer possible. the plan is found with Simulated Annealing:
///   1. greedy start   -> main router, then each satellite on the grid point that helps the most
///   2. annealing      -> random moves of one node; better plans are always kept, worse plans are kept
///                        with probability exp(Δ/T), so the search can leave local optima; T and the
///                        move size shrink over time (wide exploration first, fine tuning at the end)
///   3. possible spots -> few discrete places, so every combination is evaluated (exact optimum)
///
/// model: a client roams to the strongest node (signal = max over nodes); satellites use wireless
/// backhaul, so each one needs a usable link to the tree that starts at the main router.
/// </summary>
public partial class RouterOptimizationService
{
    // annealing schedule (score units 0..1)
    private const int    SA_ITERATIONS       = 3000;
    private const double SA_T_START          = 0.05;    // a plan 0.05 worse is accepted with p = 1/e at the start
    private const double SA_T_END            = 0.0005;  // practically greedy at the end
    private const double SA_STEP_START_RATIO = 0.25;    // first moves: up to 1/4 of the surveyed area
    private const int    SA_SEED             = 42;      // fixed seed: the same project gives the same plan

    /// <summary>random seed of the annealing; fixed by default (reproducible plans), changed only by tests.</summary>
    public int AnnealingSeed { get; set; } = SA_SEED;

    private const int MESH_MAX_COMBINATIONS = 200_000;  // spot mode: exhaustive limit

    // wireless backhaul between nodes: full score at -65 dBm, zero at -80 dBm
    private const double BACKHAUL_GOOD_DBM = -65.0;
    private const double BACKHAUL_ZERO_DBM = -80.0;

    // mesh weights: the backhaul replaces the position criterion of the single-router score
    // (edges and corners are fine for a satellite, a weak link between nodes is not)
    private const double MESH_W_MIN = 0.50, MESH_W_UNIFORMITY = 0.30, MESH_W_BACKHAUL = 0.20;
    private const double MESH_WZ_ZONES = 0.40, MESH_WZ_MIN = 0.25, MESH_WZ_UNIFORMITY = 0.15, MESH_WZ_BACKHAUL = 0.20;

    private readonly record struct MeshScore(
        double Total, double MinSignal, double Uniformity, double Backhaul, double? Zones);

    /// <summary>
    /// every point the mesh score looks at, in one array, so the signal of one node to all of them
    /// is one row (double[]). moving one node recomputes only its row, not the whole plan.
    ///   Points[0 .. EvalCount)  -> whole-home evaluation points (weights as in ScorePosition)
    ///   Points[EvalCount ..]    -> priority zone samples (ranges in Zones)
    /// </summary>
    private sealed class MeshSamples
    {
        public required Point[]  Points    { get; init; }
        public required double[] Weights   { get; init; }
        public required int      EvalCount { get; init; }
        public required List<(OptimizationZone Zone, int Start, int Count)> Zones { get; init; }
    }

    /// <summary>
    /// mesh plan on the model and zones of the last Optimize() call (same calibration, same constraints):
    ///   - KeepMainFixed with a known current router -> only the satellites are placed
    ///   - otherwise the main router moves too (inside the relocation limit, if any)
    ///   - possible spots marked -> every node goes on a spot
    /// `singleResults` (the output of Optimize) are used to compare the mesh with one router.
    /// </summary>
    public RouterCandidate OptimizeMesh(
        MeshSettings settings,
        Point? currentRouter,
        List<HeatmapPoint>? measuredPoints,
        IReadOnlyList<RouterCandidate> singleResults)
    {
        var ctx = _ctx ?? throw new InvalidOperationException("Rulează mai întâi optimizarea pentru un singur router.");
        int k = Math.Clamp(settings.Nodes, 2, 4);
        bool mainFixed = settings.KeepMainFixed && currentRouter.HasValue;

        var bestSingle = singleResults.First(c => c.Rank == 1);
        var current    = singleResults.FirstOrDefault(c => c.IsCurrentRouter);
        var samples    = BuildMeshSamples(ctx);

        // 1. search: exhaustive on the possible spots, annealing otherwise
        var (nodes, score, info) = ctx.Spots.Count > 0
            ? SearchMeshSpots(k, mainFixed ? currentRouter : null, samples, ctx)
            : SearchMeshAnnealing(k, mainFixed ? currentRouter!.Value : bestSingle.Position, mainFixed, samples, ctx);

        // 2. backhaul tree of the final plan + full simulation (stats, weakest point, zones);
        //    nodes are renumbered in the order they join the tree, so every node links to a lower number
        nodes = BackhaulTree(nodes, ctx).Order.Select(i => nodes[i]).ToList();
        var (parents, links, _) = BackhaulTree(nodes, ctx);
        var meshNodes = nodes.Select((p, i) => new MeshNode(p, i == 0, parents[i], links[i])).ToList();

        var sim = Simulate(RouterCandidate.MeshRank, nodes, isCurrent: false,
                           new ScoreBreakdown(score.Total, score.MinSignal, score.Uniformity, 0, score.Zones),
                           measuredPoints, ctx);

        double? movedM = currentRouter is Point cur ? Distance(nodes[0], cur) / ctx.Ppm : null;

        // 3. explanations
        var reasons = BuildMeshReasons(sim.Stats, sim.Weakest, sim.Zones, score, meshNodes, info,
                                       bestSingle, current, mainFixed, movedM, ctx);

        return new RouterCandidate
        {
            Rank                 = RouterCandidate.MeshRank,
            Position             = nodes[0],
            Score                = score.Total,
            MinSignalScore       = score.MinSignal,
            UniformityScore      = score.Uniformity,
            ZoneScore            = score.Zones,
            BackhaulScore        = score.Backhaul,
            Stats                = sim.Stats,
            WeakestSignal        = sim.Weakest,
            Zones                = sim.Zones,
            DistanceFromCurrentM = movedM,
            Reasons              = reasons,
            MeshNodes            = meshNodes,
            MeshSearch           = info
        };
    }

    // search

    /// <summary>
    /// greedy start + Simulated Annealing (free placement inside the surveyed area).
    /// </summary>
    private (List<Point> Nodes, MeshScore Score, MeshSearchInfo Info) SearchMeshAnnealing(
        int k, Point mainStart, bool mainFixed, MeshSamples samples, SearchContext ctx)
    {
        var rnd = new Random(AnnealingSeed);
        var (minX, minY, maxX, maxY) = ctx.SearchBounds; // survey box, or the home outline (v2.10)

        // 1. greedy start: each satellite on the coarse grid point that raises the score the most
        var grid = GenerateBoundedCandidateGrid(ctx.SearchBounds, COARSE_STEP)
            .Where(p => !IsForbidden(p, ctx))
            .ToList();
        if (grid.Count == 0)
            throw new InvalidOperationException("Toate pozițiile posibile pentru nodurile mesh sunt în zone interzise.");

        var gridRows = grid.Select(p => SignalRow(p, samples, ctx)).ToList();   // computed once, reused per satellite
        var nodes = new List<Point>    { mainStart };
        var rows  = new List<double[]> { SignalRow(mainStart, samples, ctx) };

        for (int s = 1; s < k; s++)
        {
            int bestIdx = 0;
            double bestTotal = double.MinValue;
            for (int g = 0; g < grid.Count; g++)
            {
                nodes.Add(grid[g]); rows.Add(gridRows[g]);
                double total = ScoreMesh(rows, nodes, samples, ctx).Total;
                nodes.RemoveAt(nodes.Count - 1); rows.RemoveAt(rows.Count - 1);

                if (total > bestTotal) { bestTotal = total; bestIdx = g; }
            }
            nodes.Add(grid[bestIdx]);
            rows.Add(gridRows[bestIdx]);
        }

        var currentScore = ScoreMesh(rows, nodes, samples, ctx);
        double initial   = currentScore.Total;
        var bestNodes    = nodes.ToList();
        var bestScore    = currentScore;

        // 2. annealing on the movable nodes (the main router stays when it is fixed)
        var movable = Enumerable.Range(mainFixed ? 1 : 0, mainFixed ? k - 1 : k).ToList();
        double stepStart = SA_STEP_START_RATIO * Math.Max(maxX - minX, maxY - minY);
        double cooling   = Math.Pow(SA_T_END / SA_T_START, 1.0 / SA_ITERATIONS);
        double t = SA_T_START;
        int accepted = 0;

        for (int it = 0; it < SA_ITERATIONS; it++, t *= cooling)
        {
            // 2a. move one node; the step shrinks with the temperature (never below the fine grid step)
            int idx = movable[rnd.Next(movable.Count)];
            double sigma = Math.Max(FINE_STEP, stepStart * t / SA_T_START);
            var candidate = new Point(
                Math.Clamp(nodes[idx].X + Gaussian(rnd) * sigma, minX, maxX),
                Math.Clamp(nodes[idx].Y + Gaussian(rnd) * sigma, minY, maxY));

            // the relocation limit applies to the main router only; satellites just avoid forbidden zones
            bool allowed = idx == 0 ? IsAllowed(candidate, ctx) : !IsForbidden(candidate, ctx);
            if (!allowed) continue;

            var oldPos = nodes[idx];
            var oldRow = rows[idx];
            nodes[idx] = candidate;
            rows[idx]  = SignalRow(candidate, samples, ctx);
            var score  = ScoreMesh(rows, nodes, samples, ctx);

            // 2b. Metropolis criterion
            double delta = score.Total - currentScore.Total;
            if (delta >= 0 || rnd.NextDouble() < Math.Exp(delta / t))
            {
                currentScore = score;
                accepted++;
                if (score.Total > bestScore.Total)
                {
                    bestScore = score;
                    bestNodes = nodes.ToList();
                }
            }
            else
            {
                nodes[idx] = oldPos;
                rows[idx]  = oldRow;
            }
        }

        return (bestNodes, bestScore,
                new MeshSearchInfo(false, SA_ITERATIONS, accepted, initial, bestScore.Total));
    }

    /// <summary>
    /// possible spots marked by the user: every combination of K nodes is scored (exact optimum).
    /// the signal rows are computed once per spot, so a combination costs only a max over rows.
    /// </summary>
    private (List<Point> Nodes, MeshScore Score, MeshSearchInfo Info) SearchMeshSpots(
        int k, Point? fixedMain, MeshSamples samples, SearchContext ctx)
    {
        var spots = ctx.Spots.Where(s => !IsForbidden(s.Position, ctx)).Select(s => s.Position).ToList();
        int needed = fixedMain.HasValue ? k - 1 : k;
        if (spots.Count < needed)
            throw new InvalidOperationException(
                $"Pentru un mesh cu {k} noduri sunt necesare cel puțin {needed} locuri posibile valide " +
                $"(în afara zonelor interzise); acum sunt {spots.Count}. Marchează mai multe locuri sau alege mai puține noduri.");

        var rows = spots.Select(p => SignalRow(p, samples, ctx)).ToList();

        // 1. who can be the main router: the fixed current router, or any spot inside the relocation limit
        var mains = fixedMain.HasValue
            ? new List<int> { -1 }
            : Enumerable.Range(0, spots.Count).Where(i => IsAllowed(spots[i], ctx)).ToList();
        if (mains.Count == 0)
            throw new InvalidOperationException(
                "Niciun loc posibil nu respectă limita de mutare pentru routerul principal. Mărește distanța de mutare.");

        double combos = mains.Count * Binomial(fixedMain.HasValue ? spots.Count : spots.Count - 1, k - 1);
        if (combos > MESH_MAX_COMBINATIONS)
            throw new InvalidOperationException(
                $"Prea multe combinații de locuri posibile ({combos:N0}). Șterge din locuri sau alege mai puține noduri.");

        double[]? fixedRow = fixedMain is Point fm ? SignalRow(fm, samples, ctx) : null;

        // 2. every main x every set of satellites
        List<Point>? bestNodes = null;
        MeshScore bestScore = default;
        double worst = double.MaxValue;
        int evaluated = 0;

        foreach (int main in mains)
        {
            var others = Enumerable.Range(0, spots.Count).Where(i => i != main).ToList();
            foreach (var combo in Combinations(others, k - 1))
            {
                var nodes = new List<Point>(k);
                var nodeRows = new List<double[]>(k);
                nodes.Add(main < 0 ? fixedMain!.Value : spots[main]);
                nodeRows.Add(main < 0 ? fixedRow! : rows[main]);
                foreach (int i in combo) { nodes.Add(spots[i]); nodeRows.Add(rows[i]); }

                var score = ScoreMesh(nodeRows, nodes, samples, ctx);
                evaluated++;
                if (score.Total < worst) worst = score.Total;
                if (bestNodes == null || score.Total > bestScore.Total)
                {
                    bestScore = score;
                    bestNodes = nodes;
                }
            }
        }

        return (bestNodes!, bestScore, new MeshSearchInfo(true, evaluated, 0, worst, bestScore.Total));
    }

    // scoring

    private MeshSamples BuildMeshSamples(SearchContext ctx)
    {
        var points  = ctx.EvaluationPoints.Select(e => e.point).ToList();
        var weights = ctx.EvaluationPoints.Select(e => e.weight).ToList();
        int evalCount = points.Count;

        var zones = new List<(OptimizationZone Zone, int Start, int Count)>();
        foreach (var (zone, zoneSamples) in ctx.PriorityZones)
        {
            zones.Add((zone, points.Count, zoneSamples.Count));
            points.AddRange(zoneSamples);
            weights.AddRange(Enumerable.Repeat(0.0, zoneSamples.Count));
        }

        return new MeshSamples
        {
            Points = points.ToArray(), Weights = weights.ToArray(), EvalCount = evalCount, Zones = zones
        };
    }

    /// <summary>simulated signal of one node at every sample point.</summary>
    private double[] SignalRow(Point node, MeshSamples samples, SearchContext ctx)
    {
        var row = new double[samples.Points.Length];
        for (int j = 0; j < row.Length; j++)
            row[j] = SignalAt(node, samples.Points[j], ctx.Obstacles, ctx.WallSegments, ctx.Ppm);
        return row;
    }

    /// <summary>
    /// mesh score: the same min-signal / uniformity / zone terms as ScorePosition, computed on the
    /// best node per point, plus the backhaul quality. a node below -80 dBm to the rest of the mesh is
    /// practically disconnected, so the whole plan is halved (strong push away from such plans).
    /// </summary>
    private MeshScore ScoreMesh(IReadOnlyList<double[]> rows, IReadOnlyList<Point> nodes, MeshSamples samples, SearchContext ctx)
    {
        int n = samples.Points.Length;
        var combined = new double[n];
        for (int j = 0; j < n; j++)
        {
            double best = rows[0][j];
            for (int i = 1; i < rows.Count; i++)
                if (rows[i][j] > best) best = rows[i][j];
            combined[j] = best;
        }

        // 1. min signal + uniformity over the whole-home evaluation points
        double min = double.MaxValue, sum = 0, weightSum = 0;
        for (int j = 0; j < samples.EvalCount; j++)
        {
            if (combined[j] < min) min = combined[j];
            sum       += combined[j] * samples.Weights[j];
            weightSum += samples.Weights[j];
        }
        double avg = sum / weightSum;
        double variance = 0;
        for (int j = 0; j < samples.EvalCount; j++)
            variance += (combined[j] - avg) * (combined[j] - avg);
        variance /= samples.EvalCount;

        double uniformity    = 1.0 / (1.0 + variance / 100.0);
        double normalizedMin = Math.Clamp((min + 90.0) / 60.0, 0.0, 1.0);

        // 2. backhaul: every satellite scored on its link to the tree
        var (_, links, _) = BackhaulTree(nodes, ctx);
        var satelliteLinks = links.Where(l => l.HasValue).Select(l => l!.Value).ToList();
        double backhaul = satelliteLinks.Count == 0 ? 1.0
            : satelliteLinks.Average(l => Math.Clamp((l - BACKHAUL_ZERO_DBM) / (BACKHAUL_GOOD_DBM - BACKHAUL_ZERO_DBM), 0.0, 1.0));
        bool disconnected = satelliteLinks.Any(l => l < BACKHAUL_ZERO_DBM);

        // 3. zones, same formula as ScorePosition
        double? zonesScore = null;
        if (samples.Zones.Count > 0)
        {
            double zoneSum = 0, importanceSum = 0;
            foreach (var (zone, start, count) in samples.Zones)
            {
                int meeting = 0;
                double soft = 0;
                for (int j = start; j < start + count; j++)
                {
                    if (combined[j] >= zone.TargetDbm) meeting++;
                    soft += Math.Clamp((combined[j] - (zone.TargetDbm - 15.0)) / 15.0, 0.0, 1.0);
                }
                double zoneScore = 0.7 * meeting / count + 0.3 * soft / count;
                int importance = Math.Clamp(zone.Importance, 1, 3);
                zoneSum       += zoneScore * importance;
                importanceSum += importance;
            }
            zonesScore = zoneSum / importanceSum;
        }

        double total = zonesScore is double zs
            ? zs * MESH_WZ_ZONES + normalizedMin * MESH_WZ_MIN + uniformity * MESH_WZ_UNIFORMITY + backhaul * MESH_WZ_BACKHAUL
            : normalizedMin * MESH_W_MIN + uniformity * MESH_W_UNIFORMITY + backhaul * MESH_W_BACKHAUL;
        if (disconnected) total *= 0.5;

        return new MeshScore(total, normalizedMin, uniformity, backhaul, zonesScore);
    }

    /// <summary>
    /// backhaul topology: a tree rooted at the main router (index 0), grown like Prim's algorithm on the
    /// strongest links (each step connects the outside node with the best link to a node already in the tree).
    /// returns, per node, its parent index and the link signal (null for the main router),
    /// plus the order in which the nodes joined the tree (main router first).
    /// </summary>
    private (int?[] Parents, double?[] Links, List<int> Order) BackhaulTree(IReadOnlyList<Point> nodes, SearchContext ctx)
    {
        int k = nodes.Count;
        var parents = new int?[k];
        var links   = new double?[k];
        var inTree  = new bool[k];
        var order   = new List<int>(k) { 0 };
        inTree[0] = true;

        for (int step = 1; step < k; step++)
        {
            int bestA = 0, bestB = -1;
            double bestLink = double.MinValue;
            for (int a = 0; a < k; a++)
            {
                if (!inTree[a]) continue;
                for (int b = 0; b < k; b++)
                {
                    if (inTree[b]) continue;
                    // node-to-node link: the model only, the measurement correction (v2.9) describes
                    // what a client gets at a place, not a router-to-router backhaul
                    double s = ModelSignalAt(nodes[a], nodes[b], ctx.Obstacles, ctx.WallSegments, ctx.Ppm);
                    if (s > bestLink) { bestLink = s; bestA = a; bestB = b; }
                }
            }
            inTree[bestB]  = true;
            parents[bestB] = bestA;
            links[bestB]   = bestLink;
            order.Add(bestB);
        }

        return (parents, links, order);
    }

    // explanations

    private static List<string> BuildMeshReasons(
        CoverageStats stats,
        double weakest,
        List<ZoneResult> zones,
        MeshScore score,
        List<MeshNode> nodes,
        MeshSearchInfo info,
        RouterCandidate bestSingle,
        RouterCandidate? current,
        bool mainFixed,
        double? movedM,
        SearchContext ctx)
    {
        var reasons = new List<string>();
        static int Pct(double v) => (int)Math.Round(v * 100);
        int k = nodes.Count;
        string satellites = k - 1 == 1 ? "1 nod satelit" : $"{k - 1} noduri satelit";

        // 1. what the plan is
        string main = mainFixed ? "routerul principal rămâne pe loc"
                    : movedM is double m ? (m < 1.0 ? "routerul principal rămâne practic pe loc" : $"routerul principal se mută ~{m:F1} m")
                    : "routerul principal în poziția optimă";
        string plan = $"Sistem mesh cu {k} noduri: {main} + {satellites}.";
        if (ctx.Spots.Count > 0) plan += " Toate nodurile sunt în locurile posibile marcate de tine.";
        reasons.Add(plan);

        // 2. score breakdown (backhaul replaces the position criterion)
        string breakdown = $"Scor mesh {Pct(score.Total)}/100 — semnal minim {Pct(score.MinSignal)}%, " +
                           $"uniformitate {Pct(score.Uniformity)}%, legături între noduri {Pct(score.Backhaul)}%";
        if (score.Zones is double zs) breakdown += $", zone prioritare {Pct(zs)}%";
        reasons.Add(breakdown + ".");

        // 3. compared with one router (best single position) and with today
        double gain = weakest - bestSingle.WeakestSignal;
        string vsSingle = $"Față de cel mai bun router unic (varianta #1): cel mai slab punct {weakest:F0} dBm în loc de " +
                          $"{bestSingle.WeakestSignal:F0} dBm";
        if (Math.Abs(gain) >= 1) vsSingle += gain > 0 ? $" (+{gain:F0} dB)" : $" ({gain:F0} dB)";
        if (Math.Abs(stats.CoveragePercent - bestSingle.Stats.CoveragePercent) >= 1)
            vsSingle += $", acoperire {stats.CoveragePercent:F0}% în loc de {bestSingle.Stats.CoveragePercent:F0}%";
        reasons.Add(vsSingle + ".");

        if (current != null)
            reasons.Add($"Față de routerul actual: cel mai slab punct {weakest:F0} dBm în loc de {current.WeakestSignal:F0} dBm.");

        // 4. priority zones
        foreach (var z in zones)
            reasons.Add(ZoneReason(z));

        // 5. every backhaul link
        for (int i = 1; i < k; i++)
        {
            if (nodes[i].ParentIndex is not int parent || nodes[i].BackhaulDbm is not double link) continue;
            string to = parent == 0 ? "routerul principal" : $"nodul {parent + 1}";
            string line = $"Nodul {i + 1} se leagă de {to}: {link:F0} dBm ({MeshNode.LinkQuality(link)})";
            if (link < -75) line += " — mută nodul mai aproape de nodul de care se leagă sau folosește cablu Ethernet";
            reasons.Add(line + ".");
        }

        // 6. how the plan was found
        reasons.Add(info.Exhaustive
            ? $"Evaluate toate cele {info.Iterations} combinații de locuri posibile — rezultatul e optimul exact pentru aceste locuri."
            : $"Găsit cu Simulated Annealing: {info.Iterations} iterații, {info.AcceptedMoves} mutări acceptate; " +
              $"plasarea greedy de pornire avea {Pct(info.InitialScore)}/100, rezultatul final {Pct(info.FinalScore)}/100.");

        // 7. honest note when a mesh brings little
        if (gain < 2)
            reasons.Add("Câștigul față de un singur router bine poziționat e mic (sub 2 dB în cel mai slab punct): " +
                        "pentru această casă un singur router mutat corect poate fi suficient.");

        reasons.Add("Regula practică pentru mesh wireless: fiecare nod ar trebui să primească cel puțin -65 dBm " +
                    "de la nodul de care se leagă; sub această valoare viteza dintre noduri scade.");

        return reasons;
    }

    // helpers

    /// <summary>standard normal sample (Box-Muller).</summary>
    private static double Gaussian(Random rnd)
    {
        double u1 = 1.0 - rnd.NextDouble();
        double u2 = rnd.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    private static double Binomial(int n, int r)
    {
        if (r < 0 || r > n) return 0;
        double result = 1;
        for (int i = 1; i <= r; i++)
            result = result * (n - r + i) / i;
        return result;
    }

    /// <summary>every subset of `r` items of `items`, in order.</summary>
    private static IEnumerable<int[]> Combinations(IReadOnlyList<int> items, int r)
    {
        var idx = new int[r];
        for (int i = 0; i < r; i++) idx[i] = i;
        if (r > items.Count) yield break;

        while (true)
        {
            yield return idx.Select(i => items[i]).ToArray();

            // 1. find the rightmost index that can still move right
            int pos = r - 1;
            while (pos >= 0 && idx[pos] == items.Count - r + pos) pos--;
            if (pos < 0) yield break;

            // 2. move it and reset everything after it
            idx[pos]++;
            for (int i = pos + 1; i < r; i++) idx[i] = idx[i - 1] + 1;
        }
    }
}
