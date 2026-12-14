// Adapted from SpireNet host SpireHost.Obs (https://github.com/YuuLuo/spirenet), MIT License, Copyright (c) 2026 YuuLuo.
// See THIRD_PARTY_NOTICES.md at the repository root. Namespaces and the host-only types were changed; the encoding logic is the original.
using System;
using System.Collections.Generic;
using System.Numerics;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.ValueProps;





namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// The calc trailer tables TURN / FOE / ROUTE (notes/calc/contract.md; RESET flag CALC): turn-end forecast of the acting
/// seat (or each active seat in co-op), per-enemy kill sums, per-reachable-node route summary.
///
/// Every number is a pure function of the rows this encoder has just staged (the v1 tables: GLOBAL, SEATS, CREATURES,
/// POWERS, INTENTS, RELICS, CARDS + their staged VARS, MAP_NODES, MAP_EDGES) plus fixed rule knowledge and public combat
/// history / card properties. Nothing of the game is written, no RNG, pile order or hidden state is read.
/// </summary>
public sealed partial class ObsEncoder
{
    // ---- vocab ids, resolved once (a missing name throws for required ids) ----
    private bool _calcReady;

    private int _cRest, _cShop, _cElite, _cMonster, _cUnknownNode;

    private int CalcId(string cat, string name)
    {
        if (!_v[cat].Index.TryGetValue(name, out int id))
        {
            throw new InvalidOperationException($"calc: vocab {cat} has no entry {name}");
        }
        return id;
    }

    /// <summary>ROUTE-only part of CalcResolve (the original resolves ~100 combat ids and four ModelDb relic reads here).</summary>
    private void CalcResolve()
    {
        _cRest = CalcId(Ev.MapPointType, "RestSite");
        _cShop = CalcId(Ev.MapPointType, "Shop");
        _cElite = CalcId(Ev.MapPointType, "Elite");
        _cMonster = CalcId(Ev.MapPointType, "Monster");
        _cUnknownNode = CalcId(Ev.MapPointType, "Unknown");
        _calcReady = true;
    }

    /// <summary>Stages the three calc tables of this frame (called by Finish when Options.Calc, before Build).</summary>
    private void EncodeCalc()
    {
        if (!_calcReady)
        {
            CalcResolve();
        }
        if (_w.Count(T.MapNodes) > 0)
        {
            CalcRoute();
        }
    }


    // =====================================================================================================
    //  ROUTE (contract 1.7)
    // =====================================================================================================

    private const int RouteInf = int.MaxValue / 4;

    private readonly int[] _rType = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rChildStart = new int[SchemaX1.RouteMaxRows + 1];

    private readonly int[] _rChild = new int[512];

    private readonly int[] _rOutDeg = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rColor = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rOrder = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rStack = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rIter = new int[SchemaX1.RouteMaxRows];

    private readonly int[] _rBoss = new int[SchemaX1.RouteMaxRows], _rRest = new int[SchemaX1.RouteMaxRows], _rShop = new int[SchemaX1.RouteMaxRows],
        _rERest = new int[SchemaX1.RouteMaxRows], _rFRest = new int[SchemaX1.RouteMaxRows], _rEBoss = new int[SchemaX1.RouteMaxRows],
        _rFBoss = new int[SchemaX1.RouteMaxRows];

    private readonly ulong[] _rReachLo = new ulong[SchemaX1.RouteMaxRows], _rReachHi = new ulong[SchemaX1.RouteMaxRows];


    private void CalcRoute()
    {
        int n = _w.Count(T.MapNodes);
        if (n > SchemaX1.RouteMaxRows)
        {
            throw new InvalidOperationException($"calc: {n} MAP_NODES rows > {SchemaX1.RouteMaxRows}");
        }
        int boss = -1, second = -1;
        for (int i = 0; i < n; i++)
        {
            int fl = _w.Get(T.MapNodes, i, MapNodeC.Flags);
            if ((fl & MapNodeFlag.Boss) != 0)
            {
                if (boss >= 0)
                {
                    throw new InvalidOperationException("calc: two BOSS map nodes");
                }
                boss = i;
            }
            if ((fl & MapNodeFlag.SecondBoss) != 0)
            {
                if (second >= 0)
                {
                    throw new InvalidOperationException("calc: two SECOND_BOSS map nodes");
                }
                second = i;
            }
            _rType[i] = _w.Get(T.MapNodes, i, MapNodeC.PointType);
            _rOutDeg[i] = 0;
        }
        if (boss < 0)
        {
            throw new InvalidOperationException("calc: no BOSS map node");
        }
        // ---- adjacency (CSR): MAP_EDGES + (m -> BOSS) for sinks + (BOSS -> SECOND_BOSS) ----
        int ne = _w.Count(T.MapEdges);
        for (int k = 0; k < ne; k++)
        {
            int from = _w.Get(T.MapEdges, k, MapEdgeC.From), to = _w.Get(T.MapEdges, k, MapEdgeC.To);
            if ((uint)from >= (uint)n || (uint)to >= (uint)n)
            {
                throw new InvalidOperationException($"calc: MAP_EDGES row {k} ({from} -> {to}) outside {n} nodes");
            }
            _rOutDeg[from]++;
        }
        bool bossToSecond = false;
        if (second >= 0)
        {
            for (int k = 0; k < ne; k++)
            {
                if (_w.Get(T.MapEdges, k, MapEdgeC.From) == boss && _w.Get(T.MapEdges, k, MapEdgeC.To) == second)
                {
                    bossToSecond = true;
                }
            }
        }
        int total = 0;
        for (int i = 0; i < n; i++)
        {
            _rChildStart[i] = total;
            int deg = _rOutDeg[i];
            if (deg == 0 && i != boss && i != second)
            {
                deg = 1; // the added edge to the boss
            }
            if (i == boss && second >= 0 && !bossToSecond)
            {
                deg++;
            }
            total += deg;
        }
        _rChildStart[n] = total;
        if (total > _rChild.Length)
        {
            throw new InvalidOperationException($"calc: {total} map edges");
        }
        Span<int> fill = stackalloc int[n];
        for (int i = 0; i < n; i++)
        {
            fill[i] = _rChildStart[i];
        }
        for (int k = 0; k < ne; k++)
        {
            int from = _w.Get(T.MapEdges, k, MapEdgeC.From);
            _rChild[fill[from]++] = _w.Get(T.MapEdges, k, MapEdgeC.To);
        }
        for (int i = 0; i < n; i++)
        {
            if (_rOutDeg[i] == 0 && i != boss && i != second)
            {
                _rChild[fill[i]++] = boss;
            }
            if (i == boss && second >= 0 && !bossToSecond)
            {
                _rChild[fill[i]++] = second;
            }
        }

        // ---- post-order DFS (acyclicity asserted), then the minima child-first ----
        Array.Clear(_rColor, 0, n);
        int nOrd = 0;
        for (int root = 0; root < n; root++)
        {
            if (_rColor[root] != 0)
            {
                continue;
            }
            int sp = 0;
            _rStack[sp] = root;
            _rIter[sp] = _rChildStart[root];
            _rColor[root] = 1;
            sp++;
            while (sp > 0)
            {
                int v = _rStack[sp - 1];
                if (_rIter[sp - 1] < _rChildStart[v + 1])
                {
                    int c = _rChild[_rIter[sp - 1]++];
                    if (_rColor[c] == 1)
                    {
                        throw new InvalidOperationException($"calc: the map graph has a cycle through node {c}");
                    }
                    if (_rColor[c] == 0)
                    {
                        _rColor[c] = 1;
                        _rStack[sp] = c;
                        _rIter[sp] = _rChildStart[c];
                        sp++;
                    }
                    continue;
                }
                _rColor[v] = 2;
                _rOrder[nOrd++] = v;
                sp--;
            }
        }
        for (int oi = 0; oi < nOrd; oi++)
        {
            int v = _rOrder[oi];
            int type = _rType[v];
            bool rest = type == _cRest, shop = type == _cShop, elite = type == _cElite, fight = elite || type == _cMonster;
            int mBoss = RouteInf, mRest = RouteInf, mShop = RouteInf, mERest = RouteInf, mFRest = RouteInf, mEBoss = RouteInf, mFBoss = RouteInf;
            ulong lo = 0, hi = 0;
            for (int k = _rChildStart[v]; k < _rChildStart[v + 1]; k++)
            {
                int c = _rChild[k];
                mBoss = Math.Min(mBoss, _rBoss[c]);
                mRest = Math.Min(mRest, _rRest[c]);
                mShop = Math.Min(mShop, _rShop[c]);
                mERest = Math.Min(mERest, _rERest[c]);
                mFRest = Math.Min(mFRest, _rFRest[c]);
                mEBoss = Math.Min(mEBoss, _rEBoss[c]);
                mFBoss = Math.Min(mFBoss, _rFBoss[c]);
                lo |= _rReachLo[c];
                hi |= _rReachHi[c];
            }
            int ev = elite ? 1 : 0, fv = fight ? 1 : 0;
            // the SECOND_BOSS node is its own "boss" target (notes/calc/deviations.md D1)
            bool target = v == boss || v == second;
            _rBoss[v] = target ? 0 : RoutePlus(mBoss, 1);
            _rEBoss[v] = target ? 0 : RoutePlus(mEBoss, ev);
            _rFBoss[v] = target ? 0 : RoutePlus(mFBoss, fv);
            _rRest[v] = rest ? 0 : RoutePlus(mRest, 1);
            _rShop[v] = shop ? 0 : RoutePlus(mShop, 1);
            _rERest[v] = rest ? 0 : RoutePlus(mERest, ev);
            _rFRest[v] = rest ? 0 : RoutePlus(mFRest, fv);
            if (v < 64)
            {
                lo |= 1UL << v;
            }
            else
            {
                hi |= 1UL << (v - 64);
            }
            _rReachLo[v] = lo;
            _rReachHi[v] = hi;
        }
        // type masks over the non-boss nodes
        ulong restLo = 0, restHi = 0, shopLo = 0, shopHi = 0, eliteLo = 0, eliteHi = 0, unkLo = 0, unkHi = 0;
        for (int i = 0; i < n; i++)
        {
            if (i == boss || i == second)
            {
                continue;
            }
            int type = _rType[i];
            ulong blo = i < 64 ? 1UL << i : 0, bhi = i < 64 ? 0 : 1UL << (i - 64);
            if (type == _cRest)
            {
                restLo |= blo;
                restHi |= bhi;
            }
            else if (type == _cShop)
            {
                shopLo |= blo;
                shopHi |= bhi;
            }
            else if (type == _cElite)
            {
                eliteLo |= blo;
                eliteHi |= bhi;
            }
            else if (type == _cUnknownNode)
            {
                unkLo |= blo;
                unkHi |= bhi;
            }
        }
        for (int i = 0; i < n; i++)
        {
            if (_w.Get(T.MapNodes, i, MapNodeC.State) != MapNodeState.Reachable)
            {
                continue;
            }
            if (_rBoss[i] >= RouteInf)
            {
                throw new InvalidOperationException($"calc: the BOSS node is not reachable from REACHABLE map node {i}");
            }
            Span<int> row = _w.AddCalcRow(FrameWriter.CalcRoute);
            row[RouteC.OwnerRow] = i;
            row[RouteC.RowsToBoss] = _rBoss[i];
            row[RouteC.RestDist] = RouteOut(_rRest[i]);
            row[RouteC.ShopDist] = RouteOut(_rShop[i]);
            row[RouteC.ElitesToRest] = RouteOut(_rERest[i]);
            row[RouteC.FightsToRest] = RouteOut(_rFRest[i]);
            row[RouteC.ElitesToBoss] = _rEBoss[i];
            row[RouteC.FightsToBoss] = _rFBoss[i];
            ulong lo = _rReachLo[i], hi = _rReachHi[i];
            row[RouteC.NRest] = BitOperations.PopCount(lo & restLo) + BitOperations.PopCount(hi & restHi);
            row[RouteC.NShop] = BitOperations.PopCount(lo & shopLo) + BitOperations.PopCount(hi & shopHi);
            row[RouteC.NElite] = BitOperations.PopCount(lo & eliteLo) + BitOperations.PopCount(hi & eliteHi);
            row[RouteC.NUnknown] = BitOperations.PopCount(lo & unkLo) + BitOperations.PopCount(hi & unkHi);
            Stats.CalcRouteRows++;
        }
    }


    private static int RoutePlus(int m, int add) => m >= RouteInf ? RouteInf : m + add;


    private static int RouteOut(int m) => m >= RouteInf ? -1 : m;

}
