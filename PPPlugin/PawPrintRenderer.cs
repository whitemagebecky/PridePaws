using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace PridePaws;

// Draws the paw print trail on the game's full map (AreaMap) and minimap (_NaviMap) by creating native game UI nodes and attaching them to those addons.
internal sealed unsafe class PawPrintRenderer
{
    // Addon names and node IDs
    internal const string AreaMapAddonName = "AreaMap";
    internal const string NaviMapAddonName = "_NaviMap";

    // High range hopefully won't collide with other plugins despite funny number. May revisit later if this ever causes a crash
    private const uint CanvasNodeId = 800867;
    
    // Paw print nodes take their IDs from a small fixed pool of 70(currently). Collision is checked in TryAllocateNodeId()
    private const uint PawPrintNodeIdBase = 800868;
    private const int MaxPawNodeIds = PawPrintTracker.MaxPawPrints + 10;

    // Existing game nodes we anchor to.
    // If the trail disappears after a patch, check these first. SUNFLOWER REMEMBER THIS
    private const uint AreaMapViewportNodeId = 53;       // component showing the map image
    private const uint NaviMapParentNodeId = 8;          // container we add paw prints into
    private const uint NaviMapPreviousSiblingNodeId = 13; // we insert after this node
    private const uint NaviMapBackgroundNodeId = 19;     // minimap background (gives center and size)

    // Paw print size before the user's scale multiplier, and the placeholder texture-part size used until the real PNG size is known.
    private const float BasePawPrintSize = 18f;
    private const ushort PlaceholderTextureSize = 32;

    // Bit 0 of AtkResNode.DrawFlags ("IsDirty"): makes the game re-evaluate the
    // node on its next update. Named after KamiToolKit's DrawFlags.IsDirty.
    private const uint DrawFlagIsDirty = 0x1;
    private readonly Configuration configuration;
    private readonly PawPrintTracker tracker;

    // Layout inside AreaMap:
    //   <parent of node 53>
    //     node 53 (the game's map component)
    //     VV [OUR NODES] VV 
    //     canvasNode  (clips children to the map viewport)
    //       paw print image nodes

    private AtkResNode* canvasNode = null;
    private nint canvasOwnerAddress = 0; // address of the AreaMap addon the canvas belongs to


    // One Trail for AreaMap and one for _NaviMap. Each addon contains its own set of visual nodes.
    // Both trails are drawn from the same managed list of prints (tracker.PawPrints)
    private sealed class Trail
    {
        public Trail(string addonName, bool isAreaMap)
        {
            AddonName = addonName;
            IsAreaMap = isAreaMap;
        }

        // Name used to look the addon up again at cleanup time
        public readonly string AddonName;

        // True for the map. Map nodes are also registered in the addon's object list so the addon manager knows about them
        // Minimap nodes live in an existing parent's child chain.
        public readonly bool IsAreaMap;

        // Print Sequence -> address of the AtkImageNode we created for it
        public readonly Dictionary<int, nint> Nodes = new();

        // Node IDs currently in use by the nodes above. An ID is added when a node gets it and removed just before that node is freed.
        public readonly HashSet<uint> UsedNodeIds = new();

        // Which addon instance and parent node the Nodes above are attached
        // to. If either changes, the old nodes cannot be safely touched and
        // the trail is rebuilt.
        public nint Owner;
        public nint Parent;

        // The animal the nodes' textures were built for
        public string? Animal;
    }

    private readonly Trail mapTrail = new(AreaMapAddonName, isAreaMap: true);
    private readonly Trail minimapTrail = new(NaviMapAddonName, isAreaMap: false);

    // Scratch collections reused every frame 
    private readonly HashSet<int> activeSequences = new();
    private readonly List<int> expiredSequences = new();

    public PawPrintRenderer(Configuration configuration, PawPrintTracker tracker)
    {
        this.configuration = configuration;
        this.tracker = tracker;
    }

    // AreaMap is built. Make nodes
    public void OnMapSetup(AddonEvent type, AddonArgs args)
    {
        if (!configuration.MapEnabled)
        {
            return;
        }

        var handle = Plugin.GameGui.GetAddonByName(AreaMapAddonName, 1);
        if (!handle.IsNull)
        {
            EnsureMapCanvas((AddonAreaMap*)handle.Address);
        }
    }

    // AreaMap is about to be destroyed. Removing what we added
    public void OnMapFinalize(AddonEvent type, AddonArgs args) => ClearMapOverlay();

    // Registered for BOTH PreHide and PreFinalize of _NaviMap. In both cases we remove our nodes so none are left in an addon that is going away.
    public void OnMinimapRelease(AddonEvent type, AddonArgs args) => ClearTrail(minimapTrail);

    // Removes and frees every native node this renderer owns
    public void Clear()
    {
        ClearMapOverlay();
        ClearTrail(minimapTrail);
    }


    // Per-frame update for the full map
    public void OnMapUpdate(AddonEvent type, AddonArgs args)
    {
        // When the feature is off, free everything instead of keeping hidden nodes alive, to match the minimap behavior.
        // ClearMapOverlay returns immediately when there is nothing to clear
        if (!configuration.MapEnabled)
        {
            ClearMapOverlay();
            return;
        }

        var handle = Plugin.GameGui.GetAddonByName(AreaMapAddonName, 1);
        if (handle.IsNull)
        {
            return;
        }

        var areaMapAddon = (AddonAreaMap*)handle.Address;
        var addon = (AtkUnitBase*)areaMapAddon;

        if (!addon->IsVisible)
        {
            return;
        }

        if (!EnsureMapCanvas(areaMapAddon))
        {
            return;
        }

        var areaMap = &areaMapAddon->AreaMap;
        var agent = AgentMap.Instance();
        var player = Plugin.ObjectTable.LocalPlayer;
        var mapComponent = areaMap->ComponentMap;
        var playerPin = (AtkResNode*)areaMap->PlayerPin;

        // Hide the canvas if anything we depend on is missing, or if the
        // player is looking at a different map than the one they are on
        if (agent == null ||
            player == null ||
            playerPin == null ||
            mapComponent == null ||
            mapComponent->OwnerNode == null ||
            areaMap->MarkerPositionScaling <= 0f ||
            agent->CurrentMapId != agent->SelectedMapId)
        {
            canvasNode->ToggleVisibility(false);
            return;
        }

        var mapComponentNode = &mapComponent->OwnerNode->AtkResNode;

        // Make the clipping canvas cover exactly the game's map viewport.
        canvasNode->SetWidth(mapComponentNode->Width);
        canvasNode->SetHeight(mapComponentNode->Height);
        canvasNode->SetPositionFloat(mapComponentNode->X, mapComponentNode->Y);

        // Find where the player's pin is in the canvas's coordinate space.
        Vector2 center = new(playerPin->Width / 2f, playerPin->Height / 2f);

        var currentNode = playerPin;
        while (currentNode != null && currentNode != canvasNode->ParentNode)
        {
            Vector2 nodeOrigin = new(currentNode->OriginX, currentNode->OriginY);
            Vector2 nodeScale = new(currentNode->ScaleX, currentNode->ScaleY);
            Vector2 nodePosition = new(currentNode->X, currentNode->Y);

            center = (center - nodeOrigin) * nodeScale + nodeOrigin + nodePosition;
            currentNode = currentNode->ParentNode;
        }

        // Hide the canvas if the expected shared parent cannot be found.
        if (currentNode == null)
        {
            canvasNode->ToggleVisibility(false);
            return;
        }

        // The loop produced coordinates relative to the canvas's parent;
        // subtract the canvas position to make them canvas-local.
        center -= new Vector2(canvasNode->X, canvasNode->Y);

        // World units -> map pixels.
        float factor = agent->CurrentMapSizeFactorFloat * areaMap->MarkerPositionScaling;

        // Clamp the user's scale so a bad config value (0 or negative) cannot collapse or flip the prints.
        float scale = Math.Clamp(configuration.MapScale, Configuration.MinMapScale, Configuration.MaxMapScale);
        float size = BasePawPrintSize * scale;

        Render(
            mapTrail,
            addon,
            canvasNode,
            previousSiblingNode: null,
            clipToRadius: false,
            center,
            player.Position,
            factor,
            rotation: 0f,
            size,
            radius: float.PositiveInfinity);

        canvasNode->ToggleVisibility(true);
    }

    // Creates the clipping canvas for the current AreaMap instance if it does not already exist.
    // returns True if the canvas is ready to use
    private bool EnsureMapCanvas(AddonAreaMap* areaMapAddress)
    {
        if (canvasNode != null)
        {
            if (canvasOwnerAddress == (nint)areaMapAddress)
            {
                return true;
            }

            // Stale state (for example, the addon was recreated at another address). Clear it before rebuilding.
            ClearMapOverlay();
        }

        var addon = (AtkUnitBase*)areaMapAddress;
        var targetNode = areaMapAddress->GetNodeById(AreaMapViewportNodeId);

        // The addon may exist before its layout is loaded; wait until it has.
        if (targetNode == null ||
            targetNode->ParentNode == null ||
            addon->UldManager.Objects == null ||
            !addon->UldManager.ResourceFlags.HasFlag(AtkUldManagerResourceFlag.Initialized))
        {
            return false;
        }

        var uiMemorySpace = IMemorySpace.GetUISpace();
        if (uiMemorySpace == null)
        {
            return false;
        }

        // Build into locals first. The fields are only assigned once the nodes are really attached, so a failure cannot leave them half-set.
        var newCanvas = uiMemorySpace->Create<AtkResNode>();

        if (newCanvas == null)
        {
            return false;
        }

        // The canvas clips its children to its own bounds, so prints near the map edge do not spill outside the viewport.
        newCanvas->NodeId = CanvasNodeId;
        newCanvas->Type = NodeType.Res;
        newCanvas->NodeFlags = NodeFlags.Clip | NodeFlags.Visible;
        newCanvas->SetOrigin(0, 0);
        newCanvas->SetScale(1f, 1f);
        newCanvas->ToggleVisibility(false); // stays hidden until OnMapUpdate positions it

        // Register the canvas in the addon's object list BEFORE linking it into the node tree, so the addon manager already knows about it.
        if (!RegisterInObjectList(addon, newCanvas))
        {
            newCanvas->Destroy(true);
            return false;
        }

        // Link the canvas into the tree just BEFORE the game's map node (53), as its sibling, so it draws together with the map
        var canvasParentNode = targetNode->ParentNode;
        newCanvas->ParentNode = canvasParentNode;
        newCanvas->NextSiblingNode = targetNode;
        newCanvas->PrevSiblingNode = targetNode->PrevSiblingNode;

        if (newCanvas->PrevSiblingNode != null)
        {
            newCanvas->PrevSiblingNode->NextSiblingNode = newCanvas;
        }

        targetNode->PrevSiblingNode = newCanvas;
        AddChildCount(canvasParentNode);

        // From here on the canvas is part of the game's tree, so record it in the fields. ClearMapOverlay() can then undo it correctly.
        canvasNode = newCanvas;
        canvasOwnerAddress = (nint)areaMapAddress;

        RefreshNodeLists(addon, null, isAreaMap: true);

        return true;
    }

    // Removes the paw prints and the canvas from AreaMap and frees them, then resets all map state.
    private void ClearMapOverlay()
    {
        // Nothing was ever built (or it was already cleared)
        if (canvasNode == null)
        {
            ResetTrailState(mapTrail);
            canvasOwnerAddress = 0;
            return;
        }

        var handle = Plugin.GameGui.GetAddonByName(AreaMapAddonName, 1);

        // Only access native nodes if the original AreaMap instance is still present. Otherwise, the pointers may reference
        // memory that has already been freed by the game.
        if (canvasNode != null && !handle.IsNull && (nint)handle.Address == canvasOwnerAddress)
        {
            var addon = (AtkUnitBase*)handle.Address;

            // Paw prints first: they are children of the canvas.
            ClearTrail(mapTrail);

            // The canvas is always linked into the tree whenever canvasNode is set, so detach it unconditionally.
            DetachNode(canvasNode, addon, isAreaMap: true);

            // Tell the game the tree changed, so its cached draw list no longer references nodes we are about to free.
            RefreshNodeLists(addon, null, isAreaMap: true);

            canvasNode->Destroy(true);
        }
        else
        {
            Plugin.Log.Debug("AreaMap changed or closed; dropping map overlay pointers without freeing them.");
        }

        canvasNode = null;
        canvasOwnerAddress = 0;
        ResetTrailState(mapTrail);
    }

    // Per-frame update for the minimap
    public void OnMinimapDraw(AddonEvent type, AddonArgs args)
    {
        var handle = Plugin.GameGui.GetAddonByName(NaviMapAddonName, 1);
        if (handle.IsNull)
        {
            return;
        }

        var addon = (AtkUnitBase*)handle.Address;
        var background = addon->GetNodeById(NaviMapBackgroundNodeId);
        var parent = addon->GetNodeById(NaviMapParentNodeId);
        var previousSiblingNode = addon->GetNodeById(NaviMapPreviousSiblingNodeId);

        var player = Plugin.ObjectTable.LocalPlayer;
        var agent = AgentMap.Instance();

        // If the feature is off or anything we need is missing, remove our nodes so none linger in the minimap.
        if (!configuration.MinimapEnabled ||
            !addon->IsVisible ||
            background == null ||
            parent == null ||
            parent->ChildNode == null ||
            player == null ||
            agent == null ||
            addon->Scale <= 0f)
        {
            ClearTrail(minimapTrail);
            return;
        }

        float zoom = ((AddonNaviMap*)addon)->MarkerPositionScaling;
        if (zoom <= 0f)
        {
            return;
        }

        // The minimap's center, in the parent node's local coordinates.
        Vector2 center = new(
            background->X + background->Width / 2f - parent->X,
            background->Y + background->Height / 2f - parent->Y);

        // Divide by the addon's scale so prints stay the same on-screen size when the player changes the HUD scale.
        float scale = Math.Clamp(configuration.MinimapScale, Configuration.MinMinimapScale, Configuration.MaxMinimapScale);
        float size = BasePawPrintSize * scale / addon->Scale;

        // Keep each print fully inside the circular minimap.
        float radius = background->Width / 2f - size / 2f;

        Render(
            minimapTrail,
            addon,
            parent,
            previousSiblingNode,
            clipToRadius: true,
            center,
            player.Position,
            zoom * agent->CurrentMapSizeFactorFloat,
            rotation: 0f,
            size,
            radius);
    }


    // ==================================================================
    // Shared trail rendering
    // ==================================================================

    /// <summary>
    /// Synchronizes native pawprint nodes with the tracker.
    /// Creates new nodes, updates existing nodes, and removes expired nodes.
    /// Map-specific positioning, scaling, and clipping are supplied by the caller.
    /// </summary>
    /// <param name="trail">The trail to render.</param>
    /// <param name="addon">The addon containing the trail.</param>
    /// <param name="parent">The parent node of the pawprints.</param>
    /// <param name="previousSiblingNode">
    /// The sibling to insert after, or null to insert at the start
    /// of the parent's child chain.
    /// </param>
    /// <param name="clipToRadius">Whether to apply circular clipping.</param>
    /// <param name="center">Player position in the parent's local coordinate space.</param>
    /// <param name="playerPosition">Player position in world coordinates.</param>
    /// <param name="factor">Conversion factor from world units to UI units.</param>
    /// <param name="rotation">Rotation applied to pawprints, in radians.</param>
    /// <param name="size">Rendered pawprint size in local UI units.</param>
    /// <param name="radius">Clipping radius in local UI units.</param>
    private void Render(
        Trail trail,
        AtkUnitBase* addon,
        AtkResNode* parent,
        AtkResNode* previousSiblingNode,
        bool clipToRadius,
        Vector2 center,
        Vector3 playerPosition,
        float factor,
        float rotation,
        float size,
        float radius)
    {
        // If the addon instance, the parent node or the animal changed, the existing nodes are stale (wrong owner or wrong texture). Clear them
        // and start the trail over.
        if (trail.Owner != (nint)addon ||
            trail.Parent != (nint)parent ||
            trail.Animal != configuration.SelectedAnimal)
        {
            ClearTrail(trail);
            trail.Owner = (nint)addon;
            trail.Parent = (nint)parent;
            trail.Animal = configuration.SelectedAnimal;
        }

        var palette = PawPrintDesign.GetPalette(configuration.SelectedPalette);
        double now = PawPrintTracker.Now;

        float cos = MathF.Cos(rotation);
        float sin = MathF.Sin(rotation);

        activeSequences.Clear();
        expiredSequences.Clear();

        // True when we linked or unlinked any node this frame. The game's cached draw list is rebuilt ONCE after all changes, not once per node.
        bool hierarchyChanged = false;

        foreach (var paw in tracker.PawPrints)
        {
            // Every print the tracker still has is "active" (not expired).
            // Added before the clipping test so a print that is merely outside
            // the minimap circle is hidden rather than destroyed and rebuilt.
            activeSequences.Add(paw.Sequence);

            // Offset from the player in UI units. The world's Z axis is the
            // UI's Y axis (the map is viewed top-down).
            float worldX = (paw.Position.X - playerPosition.X) * factor;
            float worldZ = (paw.Position.Z - playerPosition.Z) * factor;
            Vector2 offset = new(
                worldX * cos - worldZ * sin,
                worldX * sin + worldZ * cos);

            bool hasNode = trail.Nodes.TryGetValue(paw.Sequence, out nint address);

            // Outside the visible area: hide the node if there is one, and do
            // not allocate a new one.
            if (clipToRadius && (radius < 0f || offset.LengthSquared() > radius * radius))
            {
                if (hasNode)
                {
                    ((AtkResNode*)address)->ToggleVisibility(false);
                }

                continue;
            }

            if (!hasNode)
            {
                // Fetch the texture BEFORE allocating anything. If the image is not loaded yet we skip this print with zero allocations and retry next frame.
                // Creating the node first would allocate and free it every frame while the texture loads.
                var texture = PawPrintDesign.GetPawPrintImage(configuration.SelectedAnimal, paw.Sequence);
                if (texture == null)
                {
                    continue;
                }

                var created = CreateImageNode();
                if (created == null)
                {
                    continue;
                }

                if (!LoadPawPrintTexture(created, texture))
                {
                    // Not attached yet, so it can be destroyed directly.
                    DestroyImageNode(created);
                    continue;
                }

                // Reserve a unique ID from the pool. If every ID is taken (possible only briefly, while expired nodes wait to be freed
                // at the end of this method), skip this print and retry next frame.
                if (!TryAllocateNodeId(trail, addon, paw.Sequence, out uint nodeId))
                {
                    DestroyImageNode(created);
                    continue;
                }

                // Keep the node hidden while it is being set up.
                created->ToggleVisibility(false);
                created->NodeId = nodeId;
                created->SetOrigin(created->Width / 2f, created->Height / 2f);

                address = (nint)created;
            }

            var node = (AtkImageNode*)address;

            // Position: the node's top-left corner is placed so its center
            // lands on (center + offset).
            Vector2 position = center + offset;
            node->SetPositionFloat(position.X - node->Width / 2f, position.Y - node->Height / 2f);

            // Size and rotation.
            float scale = size / node->Width;
            node->SetScale(scale, scale);
            node->SetRotation(paw.Rotation + rotation);

            // Pride color: print N takes color (N % palette length).
            // MathF.Round avoids float error turning 91 into 90 when
            // converting from 0..1 back to 0..255.
            Vector3 color = palette[paw.Sequence % palette.Length];
            node->Color.R = (byte)MathF.Round(color.X * 255f);
            node->Color.G = (byte)MathF.Round(color.Y * 255f);
            node->Color.B = (byte)MathF.Round(color.Z * 255f);

            // Fade out linearly over the print's lifetime.
            double age = now - paw.CreatedAt;
            float alpha = Math.Clamp(1f - (float)(age / tracker.Duration), 0f, 1f);
            node->Color.A = (byte)MathF.Round(alpha * 255f);

            if (!hasNode)
            {
                // Attach only after every property is set, so the game never sees a half-initialized node.
                if (!AttachNode((AtkResNode*)node, parent, addon, previousSiblingNode, trail.IsAreaMap))
                {
                    trail.UsedNodeIds.Remove(node->NodeId); // give the reserved ID back
                    DestroyImageNode(node); // not linked, so safe to free directly
                    continue;
                }

                trail.Nodes.Add(paw.Sequence, address);
                hierarchyChanged = true;

                // New nodes stay hidden until the next frame, which gives the game time to compute their inherited transforms.
                continue;
            }

            // Existing node: it has had a frame to settle, so show it.
            node->ToggleVisibility(true);
        }

        // Collect nodes whose print no longer exists in the tracker.
        foreach (var entry in trail.Nodes)
        {
            if (!activeSequences.Contains(entry.Key))
            {
                expiredSequences.Add(entry.Key);
            }
        }

        // Pass 1: detach expired nodes from the tree
        foreach (int sequence in expiredSequences)
        {
            DetachNode((AtkResNode*)trail.Nodes[sequence], addon, trail.IsAreaMap);
            hierarchyChanged = true;
        }

        // Rebuild the game's cached draw list once, now that every link and unlink for this frame is done and before anything is freed.
        if (hierarchyChanged)
        {
            RefreshNodeLists(addon, parent, trail.IsAreaMap);
        }

        // Pass 2: now that the game can no longer reach them, free the nodes.
        foreach (int sequence in expiredSequences)
        {
            var expiredNode = (AtkImageNode*)trail.Nodes[sequence];

            // Read the ID and release it BEFORE freeing; the node's memory is invalid afterwards.
            trail.UsedNodeIds.Remove(expiredNode->NodeId);

            DestroyImageNode(expiredNode);
            trail.Nodes.Remove(sequence);
        }
    }

    // Detaches and frees the trail's nodes before resetting its state.
    // If the original addon is no longer present, only reset the state.
    private static void ClearTrail(Trail trail)
    {
        if (trail.Nodes.Count > 0)
        {
            var handle = Plugin.GameGui.GetAddonByName(trail.AddonName, 1);

            if (!handle.IsNull && (nint)handle.Address == trail.Owner)
            {
                var addon = (AtkUnitBase*)handle.Address;

                // Pass 1: detach everything.
                foreach (var entry in trail.Nodes)
                {
                    DetachNode((AtkResNode*)entry.Value, addon, trail.IsAreaMap);
                }

                // Rebuild the draw list once, before freeing.
                RefreshNodeLists(addon, (AtkResNode*)trail.Parent, trail.IsAreaMap);

                // Pass 2: free.
                foreach (var entry in trail.Nodes)
                {
                    DestroyImageNode((AtkImageNode*)entry.Value);
                }
            }
            else
            {
                Plugin.Log.Debug($"{trail.AddonName} changed or closed; dropping {trail.Nodes.Count} paw node pointer(s) without freeing them.");
            }
        }

        ResetTrailState(trail);
    }

    // Forgets all nodes and ownership. Does NOT free anything
    private static void ResetTrailState(Trail trail)
    {
        trail.Nodes.Clear();
        trail.UsedNodeIds.Clear();
        trail.Owner = 0;
        trail.Parent = 0;
        trail.Animal = null;
    }

    // Searches the fixed ID pool, starting at the print's sequence-based slot.
    // Checks for collisions with our own nodes and existing addon nodes.
    // Returns false if no available ID can be found.
    private static bool TryAllocateNodeId(Trail trail, AtkUnitBase* addon, int sequence, out uint nodeId)
    {
        for (int attempt = 0; attempt < MaxPawNodeIds; attempt++)
        {
            // (long) so sequence + attempt cannot overflow near int.MaxValue.
            uint candidate = PawPrintNodeIdBase + (uint)(((long)sequence + attempt) % MaxPawNodeIds);

            if (trail.UsedNodeIds.Contains(candidate))
            {
                continue;
            }

            if (addon->GetNodeById(candidate) != null)
            {
                continue;
            }

            trail.UsedNodeIds.Add(candidate);
            nodeId = candidate;
            return true;
        }

        nodeId = 0;
        return false;
    }

    // ==================================================================
    // Native node tree helpers
    // ==================================================================
    // Terminology used below:
    //  * "child chain": the parent's children, linked by Prev/NextSiblingNode.
    //    In the hierarchy we inspected, parent->ChildNode points at the LAST
    //    sibling, and following PrevSiblingNode walks back to the first.
    //  * "object list": the addon's list of nodes it manages
    //    (addon->UldManager.Objects). Only full-map nodes are registered there.
    //  * "draw list": a cached, flattened list the game renders from. It must
    //    be rebuilt (RefreshNodeLists) after the tree changes.

    /// <summary>
    /// Links a node into the tree under <paramref name="parent"/> (and, for
    /// the map, registers it in the object list). Does NOT rebuild the draw
    /// list; the caller does that once after a batch of changes.
    /// Returns false (and changes nothing) if registration fails.
    /// </summary>
    private static bool AttachNode(
        AtkResNode* node,
        AtkResNode* parent,
        AtkUnitBase* addon,
        AtkResNode* insertAfter,
        bool isAreaMap)
    {
        // Register BEFORE touching the tree, so a failure leaves the tree intact.
        if (isAreaMap && !RegisterInObjectList(addon, node))
        {
            return false;
        }

        LinkAsChild(node, parent, insertAfter);

        if (isAreaMap)
        {
            // Mark the node dirty so the game re-evaluates it.
            node->DrawFlags |= DrawFlagIsDirty;
        }

        return true;
    }

    private static void DetachNode(AtkResNode* node, AtkUnitBase* addon, bool isAreaMap)
    {
        Unlink(node);

        if (isAreaMap)
        {
            UnregisterFromObjectList(addon, node);
        }
    }

    private static void LinkAsChild(AtkResNode* node, AtkResNode* parent, AtkResNode* insertAfter)
    {
        node->ParentNode = parent;

        // Only trust insertAfter if it really is a child of this parent.
        if (insertAfter != null && insertAfter->ParentNode == parent)
        {
            node->PrevSiblingNode = insertAfter;
            node->NextSiblingNode = insertAfter->NextSiblingNode;

            if (node->NextSiblingNode != null)
            {
                node->NextSiblingNode->PrevSiblingNode = node;
            }
            else
            {
                // We became the last sibling, and ChildNode points at the last one.
                parent->ChildNode = node;
            }

            insertAfter->NextSiblingNode = node;
        }
        else if (parent->ChildNode == null)
        {
            // First child of an empty parent.
            parent->ChildNode = node;
            node->PrevSiblingNode = null;
            node->NextSiblingNode = null;
        }
        else
        {
            // Insert at the very start of the chain: walk back to the first sibling and put the new node in front of it.
            var first = parent->ChildNode;
            while (first->PrevSiblingNode != null)
            {
                first = first->PrevSiblingNode;
            }

            node->PrevSiblingNode = null;
            node->NextSiblingNode = first;
            first->PrevSiblingNode = node;
        }

        AddChildCount(parent);
    }

    private static void Unlink(AtkResNode* node)
    {
        var parent = node->ParentNode;
        var previous = node->PrevSiblingNode;
        var next = node->NextSiblingNode;

        // Bridge the neighbors around this node.
        if (previous != null)
        {
            previous->NextSiblingNode = next;
        }

        if (next != null)
        {
            next->PrevSiblingNode = previous;
        }

        if (parent != null)
        {
            // If this was the last child, the parent must now point at the one before it.
            if (parent->ChildNode == node)
            {
                parent->ChildNode = previous;
            }

            RemoveChildCount(parent);
        }

        node->ParentNode = null;
        node->PrevSiblingNode = null;
        node->NextSiblingNode = null;
    }

    private static void AddChildCount(AtkResNode* parent)
    {
        if (parent->GetNodeType() == NodeType.Component)
        {
            return;
        }

        parent->ChildCount++;
    }

    private static void RemoveChildCount(AtkResNode* parent)
    {
        if (parent->GetNodeType() == NodeType.Component)
        {
            return;
        }

        if (parent->ChildCount > 0)
        {
            parent->ChildCount--;
        }
    }

    // Rebuilds the game's cached draw list after the tree changed.
    private static void RefreshNodeLists(AtkUnitBase* addon, AtkResNode* parent, bool isAreaMap)
    {
        addon->UldManager.UpdateDrawNodeList();

        if (isAreaMap)
        {
            addon->UpdateCollisionNodeList(false);
            return;
        }

        if (parent != null &&
            parent->ParentNode != null &&
            parent->ParentNode->GetNodeType() == NodeType.Component)
        {
            var componentNode = parent->ParentNode->GetAsAtkComponentNode();
            if (componentNode != null && componentNode->Component != null)
            {
                componentNode->Component->UldManager.UpdateDrawNodeList();
            }
        }
    }

    // Adds a node to the addon's object list, growing the game's array by one. Returns true if the node is in the list afterwards
    // If allocation fails, the original list is left untouched and false is returned.
    private static bool RegisterInObjectList(AtkUnitBase* addon, AtkResNode* node)
    {
        var objects = addon->UldManager.Objects;
        var uiMemorySpace = IMemorySpace.GetUISpace();

        if (objects == null || uiMemorySpace == null || node == null)
        {
            return false;
        }

        var oldSize = objects->NodeCount;

        // Already registered? Then there is nothing to do.
        for (int index = 0; index < oldSize; index++)
        {
            if (objects->NodeList[index] == node)
            {
                return true;
            }
        }

        var newSize = oldSize + 1;

        // Realloc preserves the existing entries.
        var newBuffer = (AtkResNode**)uiMemorySpace->AlignedRealloc(
            objects->NodeList,
            (ulong)sizeof(nint) * (uint)newSize,
            16);

        // On failure the old buffer is still valid and unchanged.
        if (newBuffer == null)
        {
            Plugin.Log.Error("Unable to expand the map object list.");
            return false;
        }

        newBuffer[oldSize] = node;
        objects->NodeList = newBuffer;
        objects->NodeCount = newSize;

        return true;
    }

    // Removes a node from the addon's object list by shifting later entries down one slot. The game's array is never reallocated or freed here.
    private static void UnregisterFromObjectList(AtkUnitBase* addon, AtkResNode* node)
    {
        var objects = addon->UldManager.Objects;
        if (objects == null || objects->NodeList == null)
        {
            return;
        }

        var count = objects->NodeCount;

        for (int found = 0; found < count; found++)
        {
            if (objects->NodeList[found] != node)
            {
                continue;
            }

            // Shift everything after the removed entry down by one.
            for (int index = found; index < count - 1; index++)
            {
                objects->NodeList[index] = objects->NodeList[index + 1];
            }

            objects->NodeList[count - 1] = null; // clear the now-unused last slot
            objects->NodeCount = count - 1;
            return;
        }
    }

    // Allocates an image node and its supporting structures in the game's
    // UI memory space. These allocations must be freed by DestroyImageNode.
    //
    // AtkImageNode
    //   -> AtkUldPartsList (collection of texture regions)
    //     -> AtkUldPart (individual texture region)
    //       -> AtkUldAsset (contains the native texture wrapper)
    //
    // If an allocation fails, free any allocations that succeeded.
    private static AtkImageNode* CreateImageNode()
    {
        var uiMemorySpace = IMemorySpace.GetUISpace();
        if (uiMemorySpace == null)
        {
            return null;
        }

        var imageNode = uiMemorySpace->Create<AtkImageNode>();
        if (imageNode == null)
        {
            return null;
        }

        var partsList = uiMemorySpace->Malloc<AtkUldPartsList>();
        var part = uiMemorySpace->Malloc<AtkUldPart>();
        var asset = uiMemorySpace->Malloc<AtkUldAsset>();

        // All-or-nothing: if any allocation failed, free the ones that succeeded (null pointers are skipped) and the node itself.
        if (partsList == null || part == null || asset == null)
        {
            if (asset != null)
            {
                IMemorySpace.Free(asset);
            }

            if (part != null)
            {
                IMemorySpace.Free(part);
            }

            if (partsList != null)
            {
                IMemorySpace.Free(partsList);
            }

            imageNode->Destroy(true);
            return null;
        }

        // Malloc returns raw, uninitialized bytes. Zero them first so no field holds garbage that could be mistaken for a valid pointer.
        *partsList = default;
        *part = default;
        *asset = default;

        asset->Id = 0;

        // Construct the embedded texture wrapper before a kernel texture is assigned to it.
        asset->AtkTexture.Ctor();

        // Describe the texture region. The real PNG size replaces these placeholder values in LoadPawPrintTexture.
        part->U = 0;
        part->V = 0;
        part->Width = PlaceholderTextureSize;
        part->Height = PlaceholderTextureSize;
        part->UldAsset = asset;

        // Link: parts list -> part, then image node -> parts list. PartId 0 selects the only part in the list.
        partsList->Id = 0;
        partsList->PartCount = 1;
        partsList->Parts = part;

        imageNode->Type = NodeType.Image;
        imageNode->PartId = 0;
        imageNode->PartsList = partsList;

        imageNode->SetWidth(PlaceholderTextureSize);
        imageNode->SetHeight(PlaceholderTextureSize);

        return imageNode;
    }

    // Acquires a native texture reference and assigns it to the image node's
    // asset. The caller must destroy the image node if loading fails.
    private static bool LoadPawPrintTexture(AtkImageNode* imageNode, IDalamudTextureWrap image)
    {
        if (imageNode == null || imageNode->PartsList == null)
        {
            Plugin.Log.Error("Image node or its parts list is null.");
            return false;
        }

        var part = imageNode->PartsList->Parts;
        var asset = part != null ? part->UldAsset : null;

        if (part == null || asset == null)
        {
            Plugin.Log.Error("Image node has no part or asset.");
            return false;
        }

        // Acquire a native kernel texture reference while preserving
        // Dalamud's shared texture wrapper.
        // DestroyImageNode releases this reference when the paw print is removed.
        nint textureAddress = Plugin.TextureProvider.ConvertToKernelTexture(image, leaveWrapOpen: true);
        if (textureAddress == 0)
        {
            return false;
        }

        var texture = (Texture*)textureAddress;

        // Make the sampled region and the node size match the real PNG so
        // scaling and centering are predictable.
        part->Width = (ushort)image.Width;
        part->Height = (ushort)image.Height;

        imageNode->SetWidth(part->Width);
        imageNode->SetHeight(part->Height);

        // Store the texture and tell the native renderer what kind it is.
        asset->AtkTexture.KernelTexture = texture;
        asset->AtkTexture.TextureType = TextureType.KernelTexture;

        return true;
    }

    // Releases the texture reference and frees the image node and its supporting allocations.
    // If previously attached, the node must be detached and the relevant draw lists refreshed before destruction.
    private static void DestroyImageNode(AtkImageNode* imageNode)
    {
        if (imageNode == null)
        {
            return;
        }

        var partsList = imageNode->PartsList;
        if (partsList == null)
        {
            // No supporting allocations to free.
            imageNode->Destroy(true);
            return;
        }

        var part = partsList->Parts;
        var asset = part != null ? part->UldAsset : null;

        // Disconnect the list from the node first, so destroying the node
        // cannot try to clean the list up a second time (a double free).
        imageNode->PartsList = null;

        if (asset != null)
        {
            if (asset->AtkTexture.IsTextureReady())
            {
                asset->AtkTexture.ReleaseTexture();   // gives back the reference ConvertToKernelTexture handed us
            }

            asset->AtkTexture.KernelTexture = null;   // so nothing can release it a second time
            asset->AtkTexture.TextureType = 0;

            IMemorySpace.Free(asset);
        }

        // Free in reverse dependency order: asset (above), then part, then list.
        if (part != null)
        {
            IMemorySpace.Free(part);
        }

        IMemorySpace.Free(partsList);

        // Finally destroy the node itself and release its own allocation.
        imageNode->Destroy(true);
    }

}
