namespace JARVIS.Core;

/// <summary>
/// Built-in professional app playbooks injected only when the matching desktop app or web app is focused.
/// Merged cleanly with owner-taught rules from <see cref="PlaybookStore"/> (owner rules take priority).
/// Extensible across all app mastery tracks (photo, video, 3D, illustration, office, AI tools, games, web).
/// </summary>
public static class AppExpertise
{
    private static readonly string[] PhotoshopRules =
    {
        "Prefer apptool photo ... (direct COM ExtendScript, instant, single Ctrl+Z undo via suspendHistory) or mcp \"photoshop\" \"...\" over clicking sliders/menus blindly.",
        "Always inspect document and layer state first with apptool photo info when layers matter. For painterly reproductions of a reference image, use apptool draw paint_image \"style=oil photoshop=true\" or live Brush Tool strokes via apptool draw paint_live \"style=oil strokes=220\".",
        "Always work non-destructively: use apptool photo camera_raw \"...\" (auto-wraps active layer as Smart Object), apptool photo freq_sep \"radius=5\" (skin retouch preserving pores), and apptool photo dodge_burn (50% gray Soft Light).",
        "Use apptool photo grade \"portrait|cinematic|editorial|vivid|matte_film|bw_dramatic|clean_studio\" for cohesive Smart Filter looks, and apptool photo adjust \"curves|levels|hue_sat|color_balance|vibrance|bw\" for Adjustment Layers.",
        "Use apptool photo layer \"new|duplicate|stamp_visible|smart_object|mask|invert_mask|opacity <0-100>|blend <mode>|select <name>|toggle <name>|delete <name>\" and apptool photo export \"format=jpg|png|psd quality=10 path=...\" to keep source PSD intact.",
        "Verified Photoshop hotkeys: J Spot Healing/Remove, S Clone Stamp, B Brush, [ / ] brush size, Shift+[ / Shift+] hardness, X swap FG/BG, D reset B/W.",
        "Layer & view hotkeys: Ctrl+J duplicate layer, Ctrl+Alt+Shift+E stamp visible, Ctrl+Shift+A Camera Raw Filter, Ctrl+0 fit screen, Ctrl+1 100% zoom, Space+drag pan, Ctrl+Z undo.",
    };

    private static readonly string[] LightroomRules =
    {
        "For fast exact RAW/DNG/photo slider edits or batch presets, use apptool photo xmp \"path=<file-or-folder> preset=<name> exposure=... contrast=... highlights=... shadows=... whites=... blacks=... clarity=... texture=... dehaze=... vibrance=... saturation=... temp=... tint=...\" to edit standard .xmp sidecars non-destructively.",
        "After editing .xmp sidecars, trigger Metadata -> Read Metadata from File (or Ctrl+Alt+Shift+R where mapped) so Lightroom reloads the updated Develop values.",
        "Verified Lightroom hotkeys: D Develop, G Grid, E Loupe, R Crop, Q Healing/Remove, Shift+W Masking (Shift+M Subject/People), \\ Before/After, Y Split View.",
        "Develop & culling hotkeys: Ctrl+U Auto Tone, Ctrl+Shift+U Auto WB, Ctrl+Shift+C/V Copy/Paste Develop Settings, Ctrl+Shift+E Export, P/X/U Pick/Reject/Unflag, 1-5 Stars, Ctrl+E Edit in Photoshop, +/- nudge active slider.",
    };

    private static readonly string[] AffinityPhotoRules =
    {
        "Always work non-destructively using Live Filter Layers (Layer -> New Live Filter Layer), Adjustment Layers (Ctrl+M Curves, Ctrl+L Levels, Ctrl+U HSL), and Develop Persona for RAW.",
        "Verified Affinity Photo hotkeys: J Inpainting/Healing Brush, B Paint Brush, S Clone, C Crop, W Selection Brush, Ctrl+J Duplicate Layer, Ctrl+Shift+Alt+E Merge Visible.",
        "View & brush hotkeys: Ctrl+0 Zoom to Fit, [ / ] brush size, X toggle FG/BG colors, Q Quick Mask, Ctrl+Z undo.",
    };

    private static readonly string[] GimpRules =
    {
        "Prefer non-destructive layer copies (Ctrl+Shift+D), layer masks, and GEGL filters (GIMP 3 supports non-destructive layer filters). Use apptool photo retouch \"path=...\" for quick non-destructive file retouches when appropriate.",
        "Verified GIMP hotkeys: H Heal, C Clone, P Paintbrush, Shift+C Crop, M Move, U Fuzzy Select, Shift+Ctrl+A Select None, Ctrl+Shift+E Export As, 1 zoom 100%, Shift+J fit window, [ / ] brush size.",
    };

    private static readonly string[] PaintDotNetRules =
    {
        "Always duplicate the background layer (Ctrl+Shift+D) before applying Adjustments or Effects so edits remain reversible.",
        "Verified Paint.NET hotkeys: Ctrl+Shift+L Auto-Level, Ctrl+Shift+M Curves, Ctrl+L Levels, Ctrl+Shift+U Hue/Saturation, Ctrl+Shift+T Brightness/Contrast.",
        "Tool & layer hotkeys: L Clone Stamp, B Paintbrush, S Rectangle Select, Ctrl+Shift+N New Layer, Ctrl+Shift+X Crop to Selection, Ctrl+0 fit window.",
    };

    private static readonly string[] PhotopeaRules =
    {
        "Photopea mirrors Photoshop shortcuts and supports Layer -> New Adjustment Layer plus Smart Filters (Layer -> Smart Objects -> Convert to Smart Object first).",
        "Verified Photopea hotkeys: J Spot Healing, B Brush, S Clone, C Crop, Ctrl+J Duplicate Layer, Ctrl+Alt+Shift+S Export As, Ctrl+0 Fit, [ / ] brush size, X swap colors, Ctrl+Alt+Z step backward.",
    };

    private static readonly string[] RawEditorRules =
    {
        "Use a non-destructive parametric RAW pipeline; use apptool photo xmp \"path=... preset=...\" where Adobe XMP sidecars are compatible.",
        "Verified Darktable hotkeys: L Lighttable, D Darkroom, Z full preview, E crop/rotate (adjustments are non-destructive in history stack).",
    };

    private static readonly string[] CapCutRules =
    {
        "Prefer mcp \"capcut\" \"...\" (17 live draft/timeline tools) and apptool video capcut_drafts / capcut_info for exact microsecond edits.",
        "CapCut draft-lock safety: if a draft is open in CapCut's editor, return to CapCut Home first or use capcut_clone_draft before patching draft_content.json on disk.",
        "For fast preprocessing (silence cuts, 9:16 reframe, loudness normalize, proxies, SRT captions), run apptool video <action> \"args\" using the bundled FFmpeg.",
        "Verified CapCut hotkeys: Space Play/Pause, Ctrl+B Split, Q/W Trim Left/Right to playhead, M Marker, V Toggle visibility, Shift+Z Fit timeline, Ctrl+=/Ctrl+- Zoom, Ctrl+E Export, Up/Down jump cuts, Left/Right step frame.",
    };

    private static readonly string[] AfterEffectsRules =
    {
        "Prefer mcp \"after-effects\" \"...\" (33 live comp/layer/keyframe/effect/ExtendScript tools), apptool video ae_expr \"<name>\" for verified expressions (bounce, inertia, wiggle, typewriter, counter, loop_cycle), and apptool video ae_render for headless background renders.",
        "Always wrap custom ExtendScript in app.beginUndoGroup(\"JARVIS: ...\") / app.endUndoGroup() for single-step Ctrl+Z undo.",
        "Verified AE hotkeys: Space RAM Preview, P/S/R/T/A Transform, U Keyframes, UU Modified props, E Effects, F9 Easy Ease, Ctrl+Shift+D Split layer, Alt+[/Alt+] Trim In/Out.",
        "Comp & render hotkeys: B/N Work Area, Ctrl+Alt+Home Center anchor, Ctrl+Shift+C Pre-compose, Ctrl+M Render Queue, J/K Prev/Next keyframe.",
    };

    private static readonly string[] PremiereProRules =
    {
        "Prefer mcp \"premiere-pro\" \"...\" (41 live sequence/clip/motion/keyframe/export tools) for timeline actions, and apptool video cut_silence/reframe/proxy/normalize/srt/edl for fast FFmpeg preprocessing and FCP7 XML/EDL/SRT exchange.",
        "Verified Premiere hotkeys: J/K/L Shuttle, V Select, C Razor, Ctrl+K Cut at playhead (Ctrl+Shift+K all tracks), Q/W Ripple Trim to Playhead, Shift+Delete Ripple Delete.",
        "Navigation & export hotkeys: M Marker, I/O In/Out, \\ Fit timeline, Up/Down Jump edit points, Ctrl+D/Ctrl+Shift+D Default video/audio transitions, Ctrl+M Export.",
    };

    private static readonly string[] DaVinciResolveRules =
    {
        "Try apptool video resolve_info / resolve_markers / resolve_render first (works on Resolve Studio).",
        "If Resolve Free blocks external Python scripting, NEVER stall: generate .edl / FCP7 .xml / .srt via apptool video cut_silence \"mode=xml ...\" or apptool video edl/srt and import via File -> Import -> Timeline.",
        "Verified Resolve hotkeys: Shift+2..8 pages (Media/Cut/Edit/Fusion/Color/Fairlight/Deliver), J/K/L Shuttle, A Select, B Blade, Ctrl+B Split, Ctrl+Shift+[/] Ripple Trim, Shift+Backspace Ripple Delete.",
        "Color & view hotkeys: M Marker, Shift+Z Fit timeline, Alt+S Serial Node, Alt+P Parallel Node, Ctrl+D Bypass clip/node, Shift+D Bypass grade.",
    };

    private static readonly string[] VideoEditorOssRules =
    {
        "Combine apptool video ... (FFmpeg trim, cut_silence, reframe, normalize, proxy, srt, edl) with fast timeline hotkeys (Space Play/Pause, Shift+R or S Split, Ctrl+Z Undo).",
    };

    private static readonly string[] BlenderRules =
    {
        "Prefer mcp \"blender\" \"...\" (live execute_blender_code, get_objects_summary, render_viewport_to_path) and apptool 3d blender_recipes / blender_convert / blender_render over blind viewport clicking.",
        "Work non-destructively: prefer Modifiers over destructive applies, run Ctrl+A -> Scale before bevels/export, and evaluate the depsgraph in bpy scripts before reading deformed geometry.",
        "Verified Blender hotkeys: G/R/S Grab/Rotate/Scale (+ X/Y/Z axis lock, + Shift+Z plane), Tab Edit/Object, 1/2/3 Vert/Edge/Face, E Extrude, I Inset, Ctrl+B Bevel, Ctrl+R Loop Cut.",
        "Scene & view hotkeys: Shift+A Add, X Delete, Shift+D/Alt+D Duplicate/Linked, Ctrl+A Apply, Numpad . Frame, Z Shading Pie, N Sidebar, F12 Render, Middle-drag Orbit (Shift+Middle Pan).",
    };

    private static readonly string[] UnityRules =
    {
        "Use apptool 3d unity_info / unity_package / unity_script to inspect Editor version, URP/HDRP pipeline, UPM packages, and scaffold clean C# scripts (put UnityEditor scripts inside Assets/Editor).",
        "Verified Unity hotkeys: Q/W/E/R/T/Y Tools, F Frame Selected, Alt+Left-drag Orbit, Right-drag + WASD Flythrough, Ctrl+P Play/Stop, Ctrl+Shift+P Pause.",
        "Hierarchy & build hotkeys: Ctrl+D Duplicate, Ctrl+Shift+N Empty GameObject, Ctrl+S Save, Ctrl+Shift+B Build Profiles, V Vertex Snap.",
    };

    private static readonly string[] UnrealRules =
    {
        "Use apptool 3d unreal_info to inspect .uproject modules, Lumen/Nanite settings, and PythonScriptPlugin status before automating.",
        "NEVER rename or move .uasset files via raw filesystem — always use Content Browser or unreal.EditorAssetLibrary, and wrap batch edits in unreal.ScopedTransaction.",
        "Verified UE5 hotkeys: W/E/R Move/Rotate/Scale, Space cycle gizmo, F Focus, Right-drag + WASD Fly (Q/E down/up), G Game View, Alt+P PIE, Esc Stop PIE.",
        "Editor hotkeys: Ctrl+Space Content Drawer, End Snap to Floor, Alt+2/3/4 Wireframe/Unlit/Lit, Ctrl+Shift+S Save All.",
    };

    private static readonly string[] KiCadRules =
    {
        "Prefer direct KiCad hotkeys or mcp \"cad\" (kicad_pcb_and_drc) over navigating the top Win32 menu bar whenever possible.",
        "Schematic Editor (eeschema) hotkeys: F8 Update PCB from Schematic, A Add Symbol, P Add Power, W Add Wire, B Add Bus, L Net Label, M Move, G Drag (keep wires attached), R Rotate, X/Y Mirror, E Properties, V Edit Value, U Edit Reference, Del Delete, Esc Cancel tool, Ctrl+S Save, Ctrl+Z Undo.",
        "PCB Editor (pcbnew) hotkeys: X Route Track, V Place Via, M Move, D Drag, R Rotate, F Flip Side, B Refill Zones, E Properties, Alt+3 3D Viewer, Ctrl+S Save.",
        "When a classic Win32 dropdown menu is open, click the visible menu item or press Esc to close it before typing hotkeys.",
    };

    private static readonly string[] CadRules =
    {
        "Prefer mcp \"cad\" \"...\" (supports Fusion, Inventor, AutoCAD, Revit, SolidWorks, CATIA, NX, Creo, Onshape, FreeCAD, OpenSCAD, Build123d, STEP DFM, FEA) and apptool 3d inspect / openscad / cad_template.",
        "Model parametrically with named variables, real wall thickness, bosses/flanges/fasteners, and fillets/chamfers last. Export .STEP (AP214/AP242) for MCAD exchange or binary .STL/.3MF for 3D printing.",
    };

    private static readonly string[] MsPaintRules =
    {
        "STABILITY GUARDRAIL: Avoid clicking Windows 11 Paint's 'Edit Colors' custom color modal repeatedly (it can freeze Paint). Use the 20 ribbon swatches for interactive strokes, OR use apptool draw canvas_render / paint_image (oil|watercolor|impressionist|sketch|realistic) with clipboard=true and paste (Ctrl+V) for full-color exact art. Use apptool draw paint_live for live curved sketch strokes.",
        "Batch cohesive curve/stroke/drag shapes per turn, then look to visually verify and Ctrl+Z undo if misaligned.",
        "Verified Win11 Paint hotkeys: P Pencil, B Bucket Fill, E Eraser, S Select, T Text, Z Magnifier, Ctrl++/Ctrl+- Brush size, Ctrl+0 100%, Ctrl+1 Fit screen, Ctrl+Shift+C Copy Visible Layers, Ctrl+Shift+H Toggle Background, Shift+drag straight lines (Left=Primary color, Right=Secondary color).",
    };

    private static readonly string[] IllustratorRules =
    {
        "Prefer apptool draw ai_info / ai_shape / ai_trace / ai_export (direct COM ExtendScript, exact vector precision, no alert hangs) over blind pen clicking.",
        "Verified Illustrator hotkeys: V Selection, A Direct Selection, P Pen, Shift+C Anchor Point, M Rect, L Ellipse, T Type, I Eyedropper, Shift+M Shape Builder.",
        "Grouping & view hotkeys: Ctrl+G/Ctrl+Shift+G Group/Ungroup, Ctrl+Shift+O Create Outlines, Ctrl+0 Fit Artboard, Space+drag Pan, Ctrl+Y Outline View.",
    };

    private static readonly string[] ArtCraftRules =
    {
        "Composition-first AI canvas workflow: block layout, shapes, and references on separate layers first, then guide rendering non-destructively. Use apptool draw paint_image \"clipboard=true\" or paint_live for coarse-to-fine brushstroke painting from reference images.",
        "Standard canvas hotkeys: Space+drag Pan, Ctrl+Space+drag Zoom, R Rotate Canvas, [ / ] Brush size, Alt Eyedropper, Shift+drag Straight line, Ctrl+J Duplicate layer, Ctrl+D Deselect.",
    };

    private static readonly string[] CanvaRules =
    {
        "Prefer mcp \"canva\" \"...\" (live design creation, editing, background removal, resizing, brand kits, and exports) over manual browser clicks.",
        "Verified Canva hotkeys: T Text, R Rectangle, C Circle, L Line, Ctrl+D Duplicate, Ctrl+G/Ctrl+Shift+G Group/Ungroup, Ctrl+[/Ctrl+] Layer Order.",
    };

    private static readonly string[] InkscapeRules =
    {
        "Prefer apptool draw svg_info / svg_recolor / svg_clean / inkscape_export for batch SVG cleanup, recoloring, and high-DPI PNG/Plain-SVG export.",
        "Verified Inkscape hotkeys: S Select, N Node Tool, P Bezier Pen, R Rect, E Ellipse, T Text, D Dropper, Ctrl+Shift++/-/* Boolean Union/Diff/Intersect, Ctrl+Shift+C Object to Path, Ctrl+Shift+E Export, 1 100%, 5 Fit Page.",
    };

    private static readonly string[] KritaRules =
    {
        "Always paint non-destructively using Paint/Filter/Vector layers and clipping groups (Ctrl+Shift+G). For reference-image brushstroke painting, use apptool draw paint_image \"clipboard=true\" or paint_live.",
        "Verified Krita hotkeys: B Freehand Brush, E Toggle Eraser mode, M Mirror Canvas, Tab Canvas-Only, Ctrl+J Duplicate Layer, Space+drag Pan, Shift+drag Resize Brush, Alt+click Sample Color.",
    };

    private static readonly string[] AffinityDesignerRules =
    {
        "Verified Affinity Designer hotkeys: V Move, A Node, P Pen, M Rect, L Ellipse, T Art Text, Ctrl+G Group, Ctrl+0 Fit, Space+drag Pan.",
    };

    private static readonly string[] FigmaRules =
    {
        "Prefer mcp \"figma\" \"...\" when connected; use Ctrl+/ Quick Actions for any menu command.",
        "Verified Figma hotkeys: V Move, F Frame, R Rect, O Ellipse, P Pen, T Text, Shift+A Auto Layout, Ctrl+Alt+K Component, Shift+1 Zoom to Fit, Space+drag Pan.",
    };

    private static readonly string[] WordRules =
    {
        "Prefer apptool office word_read / word_insert / word_replace / word_export_pdf / docx_create / docx_read (instant live COM or zero-dependency OpenXML) over blind clicking.",
        "Verified Word hotkeys: Ctrl+S Save, Ctrl+B/I/U Format, Ctrl+Alt+1/2/3 Headings, Ctrl+Shift+L Bullets, Ctrl+K Link, Ctrl+H Find/Replace, Ctrl+Enter Page Break, Ctrl+Shift+E Track Changes, F7 Spelling.",
    };

    private static readonly string[] ExcelRules =
    {
        "Prefer apptool office excel_info / excel_read / excel_write / excel_export_pdf / xlsx_read / xlsx_create (supports live formulas like =SUM(...), =XLOOKUP(...)) over manual cell clicking.",
        "Verified Excel hotkeys: F2 Edit cell, Alt+= AutoSum, Ctrl+T Table, Ctrl+Shift+L Filter, Ctrl+; Today, Ctrl+Arrow Jump edge, Ctrl+Shift+Arrow Select to edge, Ctrl+PageUp/PageDown Switch sheet, F4 Toggle $ ref.",
    };

    private static readonly string[] PowerPointRules =
    {
        "Prefer apptool office ppt_info / ppt_add_slide / ppt_export_pdf / pptx_create / pptx_read over manually drawing slides.",
        "Verified PowerPoint hotkeys: Ctrl+M New Slide, Ctrl+D Duplicate, F5 Present, Shift+F5 Present from current, Alt+Shift+Left/Right Promote/Demote bullet, Ctrl+G/Ctrl+Shift+G Group/Ungroup.",
    };

    private static readonly string[] GoogleWorkspaceRules =
    {
        "Prefer mcp \"gdocs\" / \"gsheets\" / \"gslides\" / \"gdrive\" when connected for instant cloud reads/edits.",
        "Verified Google Workspace hotkeys: Alt+/ Search Menus (Docs, Sheets & Slides), Ctrl+Alt+1..3 Headings, Ctrl+Alt+M Comment, Ctrl+K Link, Ctrl+Shift+V Paste without formatting.",
    };

    private static readonly string[] NotionRules =
    {
        "Prefer mcp \"notion\" \"...\" (notion-search, notion-fetch, notion-create-pages, notion-update-page, notion-query-data-sources) over clicking UI blocks.",
        "Verified Notion hotkeys: Ctrl+P/Ctrl+K Quick Find, / Slash menu, Ctrl+Shift+1/2/3 Headings, Ctrl+Shift+4 To-do, Ctrl+Shift+7 Toggle, Ctrl+D Duplicate.",
    };

    private static readonly string[] ObsidianRules =
    {
        "Prefer apptool office vault_search / vault_daily or mcp \"obsidian\" for fast markdown vault reads and daily notes.",
        "Verified Obsidian hotkeys: Ctrl+O Quick Switcher, Ctrl+P Command Palette, Ctrl+Shift+F Global Search, Ctrl+E Toggle Reading/Editing, Ctrl+G Graph View, [[ Wikilink.",
    };

    private static readonly string[] LibreOfficeRules =
    {
        "Use apptool office docx_read/docx_create/xlsx_read/xlsx_create/pptx_read/pptx_create for OpenXML documents and apptool office office_pdf for headless PDF conversion.",
    };

    private static readonly string[] GoogleFlowRules =
    {
        "Prefer mcp \"google-flow\" or apptool ai generate \"provider=google-flow ...\" over clicking the web UI.",
        "Models: Nano Banana Pro / 2 / 2-Lite for images; Veo 3.1 Fast / Quality / Lite & Omni Flash for 4-8s videos (10s is omni-flash only).",
        "Use dry_run=true (auto_confirm=false) to verify settings without spending credits; on timeout use resume=true instead of double-submitting.",
    };

    private static readonly string[] HiggsfieldRules =
    {
        "Prefer mcp \"higgsfield\" or apptool ai generate \"provider=higgsfield ...\" over clicking the web UI.",
        "Use model=\"auto\" by default, hf_mult_motion_control for Genjutsu motion transfer, and hf_mult_replace_object for object swaps. Never auto-resubmit on timeout.",
    };

    private static readonly string[] ElevenLabsRules =
    {
        "Prefer mcp \"elevenlabs\" or apptool ai generate \"provider=elevenlabs ...\" over clicking the web UI.",
        "Always resolve a real voice_id via creative_list_voices. Use eleven_v4 for inline direction tags like [whispering] or [laughs softly], and estimate_only=true before large runs.",
    };

    private static readonly string[] KlingAiRules =
    {
        "Prefer mcp \"kling-ai\" or apptool ai generate \"provider=kling-ai ...\" over clicking the web UI.",
        "Call who_am_i first to check live models/parameters, poll query_tasks for results, and never submit duplicate trial jobs on timeout.",
    };

    private static readonly string[] AiStudioRules =
    {
        "Google AI Studio workspace: use apptool ai route / craft_prompt to select the best connected creative MCP (Google Flow Veo/Nano Banana, Higgsfield, ElevenLabs, Kling AI, Cardboard) for automated media generation.",
    };

    private static readonly string[] ChessRules =
    {
        "Move cleanly with point/drag on the board squares. Keep extra screenshots minimal — use zoom only when piece clarity is ambiguous.",
    };

    private static readonly string[] GameRules =
    {
        "Prefer hardware scan-code holdkey, keydown/keyup, apptool game look (relative 3D camera delta), apptool game combo (timed multi-key/mouse macro sequences), apptool game wait_pixel (50ms local color trigger), and apptool game run_macro.",
        "All held keys and mouse buttons auto-release on stop or owner touch. Never hook game memory or bypass anti-cheat; if elevated/kernel anti-cheat blocks SendInput, report honestly.",
    };

    private static readonly string[] BrowserRules =
    {
        "Prefer silent background lookup / fetch / weather / apptool web meta|links|tables|outline|feed|deep_search for research without disturbing open tabs, and mcp \"playwright\" / apptool web playwright for JS-rendered automation.",
        "Verified browser hotkeys: Ctrl+T New Tab, Ctrl+W Close Tab, Ctrl+Shift+T Reopen Tab, Ctrl+Tab/Ctrl+Shift+Tab Switch Tabs, Ctrl+1..8 Tab 1-8, Ctrl+9 Last Tab, Ctrl+L Address Bar, Ctrl+F Find, Ctrl+R/Ctrl+Shift+R Reload/Hard Reload, Alt+Left/Alt+Right Back/Forward, Ctrl+D Bookmark, Ctrl+J Downloads, Ctrl+H History, F12 DevTools.",
    };

    private static readonly string[] FlStudioRules =
    {
        "Use apptool audio clean|normalize|convert|trim|fade|tempo for fast FFmpeg audio prep before importing stems into FL Studio.",
        "Verified FL Studio hotkeys: Space Play/Pause, F5 Playlist, F6 Channel Rack, F7 Piano Roll, F9 Mixer, Ctrl+S Save, Ctrl+Alt+Z Undo, B Brush, P Pencil, C Cut, Ctrl+R Export WAV/MP3.",
    };

    private static readonly string[] AbletonRules =
    {
        "Use apptool audio probe|clean|normalize|convert for quick FFmpeg stem prep and loudness checks.",
        "Verified Ableton Live hotkeys: Tab Toggle Session/Arrangement, Space Play/Stop, F9 Record, Ctrl+E Split clip, Ctrl+J Consolidate, Ctrl+D Duplicate, Ctrl+Shift+T New Audio Track, Ctrl+Shift+M New MIDI Track, Ctrl+Shift+R Export.",
    };

    private static readonly string[] AudacityRules =
    {
        "For batch noise reduction, podcast mastering, loudness (-16 LUFS), format conversion, trim, fade, or tempo shifts, prefer apptool audio clean|normalize|convert|trim|fade|tempo (non-destructive).",
        "Verified Audacity hotkeys: Space Play/Stop, R Record, Ctrl+I Split clip, Ctrl+Shift+E Export Audio, Ctrl+1/Ctrl+3 Zoom In/Out, Ctrl+F Fit project, Ctrl+Z Undo.",
    };

    private static readonly string[] ReaperRules =
    {
        "Use apptool audio clean|normalize|convert|probe for instant FFmpeg voice/stem processing alongside Reaper sessions.",
        "Verified Reaper hotkeys: Space Play/Stop, R Record, S Split at edit cursor, Ctrl+T New Track, Ctrl+M Mixer, Ctrl+Alt+R Render, Ctrl+Shift+G Glue items, Shift+? Action List.",
    };

    private static readonly string[] ObsRules =
    {
        "Prefer live OBS WebSocket v5 control via apptool audio obs_status / obs_scene / obs_record / obs_stream (127.0.0.1:4455) instead of clicking OBS buttons manually.",
        "When WebSocket v5 is not enabled, guide the owner to Tools -> WebSocket Server Settings -> Enable WebSocket server (or use Watch Mode for webcam monitoring).",
    };

    private static readonly string[] VsCodeRules =
    {
        "Prefer read-only apptool dev git_status|git_diff|git_log|project_info (and mcp \"github\" when connected) for fast repo awareness without stealing focus from the editor.",
        "Verified VS Code / Cursor / Windsurf hotkeys: Ctrl+P Quick Open, Ctrl+Shift+P Command Palette, Ctrl+` Integrated Terminal, Ctrl+Shift+F Find in Files, Ctrl+B Sidebar, F12 Go to Definition, Ctrl+S Save.",
    };

    private static readonly string[] JetBrainsRules =
    {
        "Prefer read-only apptool dev git_status|git_diff|git_log|project_info for quick repo checks before editing inside JetBrains IDEs.",
        "Verified JetBrains hotkeys: Double-Shift Search Everywhere, Ctrl+Shift+A Find Action, Ctrl+Shift+F Find in Files, Alt+Enter Quick Fix, Alt+1 Project view, Ctrl+F9 Build, Shift+F10 Run, Ctrl+K Commit.",
    };

    private static readonly string[] TerminalRules =
    {
        "Keep Safety strict in terminals: prefer read-only apptool dev git_status|git_diff|git_log|project_info and apptool files folder_summary|find_duplicates over typing shell commands directly.",
        "Verified Windows Terminal hotkeys: Ctrl+Shift+T New Tab, Ctrl+Shift+D Duplicate Pane, Alt+Shift+Plus/Minus Split Pane, Ctrl+Shift+F Find, Ctrl+Tab Switch Tabs.",
    };

    private static readonly string[] TelegramRules =
    {
        "Prefer mcp \"telegram\" \"...\" (when connected) to search chats, read unread messages, and draft replies cleanly in the background.",
        "Verified Telegram Desktop hotkeys: Ctrl+F Search chat, Ctrl+K Jump to chat, Esc Close chat, Ctrl+Up/Down Navigate chats.",
    };

    private static readonly string[] DiscordRules =
    {
        "Prefer mcp \"discord\" \"...\" (when connected) for channel reads and message searches; ask before sending public messages.",
        "Verified Discord hotkeys: Ctrl+K Quick Switcher, Ctrl+F Search channel, Ctrl+Shift+M Mute mic, Ctrl+Shift+D Deafen, Alt+Up/Down Switch channels.",
    };

    private static readonly string[] SlackRules =
    {
        "Prefer mcp \"slack\" \"...\" (when connected) to read channels, summarize threads, and search workspace messages.",
        "Verified Slack hotkeys: Ctrl+K Quick Switcher, Ctrl+Shift+T Threads, Ctrl+F Search channel, Alt+Up/Down Navigate channels.",
    };

    private static readonly string[] GmailRules =
    {
        "Prefer mcp \"gmail\" \"...\" (when connected) to search inbox, read threads, and summarize unread emails silently without opening tabs.",
        "Verified Gmail shortcuts (when enabled): / Search, c Compose, r Reply, e Archive, j/k Next/Prev thread, Enter Open thread.",
    };

    private static readonly string[] ExplorerRules =
    {
        "Read the exact open folder and selected files from Native app context first. Prefer apptool files folder_summary|find_duplicates|zip_create|zip_extract|bulk_rename|organize (dry-run by default!) before dragging files manually.",
        "Verified Explorer hotkeys: Ctrl+L Address bar, Ctrl+F Search, Ctrl+Shift+N New folder, F2 Rename, Alt+Enter Properties, Ctrl+Shift+E Expand tree, Alt+Up Parent folder.",
    };

    /// <summary>Returns a normalized built-in expertise profile key for the active app/site, or empty string.</summary>
    public static string DetectProfileKey(string? app, string? bundle, string? title = null, string? nativeContext = null)
    {
        var a = (app ?? "").ToLowerInvariant();
        var b = Path.GetFileName(bundle ?? "").ToLowerInvariant();
        var t = (title ?? "").ToLowerInvariant();
        var n = (nativeContext ?? "").ToLowerInvariant();

        // Browser-hosted creative web app detection first.
        if (n.Contains("photopea.com", StringComparison.Ordinal) || t.Contains("photopea", StringComparison.Ordinal))
            return "photopea";

        if (n.Contains("canva.com", StringComparison.Ordinal) || b == "canva.exe" || a.Equals("canva", StringComparison.Ordinal) || t.Contains(" - canva", StringComparison.Ordinal))
            return "canva";

        if (n.Contains("figma.com", StringComparison.Ordinal) || b == "figma.exe" || a.Equals("figma", StringComparison.Ordinal) || t.Contains(" - figma", StringComparison.Ordinal))
            return "figma";

        if (n.Contains("getartcraft.com", StringComparison.Ordinal) || b.StartsWith("artcraft", StringComparison.Ordinal) || b.StartsWith("photocraft", StringComparison.Ordinal) || b.StartsWith("vectorcraft", StringComparison.Ordinal) || a.Contains("artcraft", StringComparison.Ordinal))
            return "artcraft";

        if (n.Contains("docs.google.com", StringComparison.Ordinal) || n.Contains("drive.google.com", StringComparison.Ordinal) || n.Contains("sheets.google.com", StringComparison.Ordinal) || n.Contains("slides.google.com", StringComparison.Ordinal))
            return "google-workspace";

        if (n.Contains("notion.so", StringComparison.Ordinal) || n.Contains("notion.site", StringComparison.Ordinal) || b == "notion.exe" || a.Equals("notion", StringComparison.Ordinal))
            return "notion";

        if (n.Contains("labs.google", StringComparison.Ordinal) || n.Contains("flow.google", StringComparison.Ordinal))
            return "google-flow";

        if (n.Contains("higgsfield.ai", StringComparison.Ordinal))
            return "higgsfield";

        if (n.Contains("elevenlabs.io", StringComparison.Ordinal))
            return "elevenlabs";

        if (n.Contains("klingai.com", StringComparison.Ordinal))
            return "kling-ai";

        if (n.Contains("aistudio.google.com", StringComparison.Ordinal))
            return "ai-studio";

        if (n.Contains("chess.com", StringComparison.Ordinal) || n.Contains("lichess.org", StringComparison.Ordinal))
            return "chess";

        if (n.Contains("web.telegram.org", StringComparison.Ordinal) || b == "telegram.exe" || a.Contains("telegram", StringComparison.Ordinal))
            return "telegram";

        if (n.Contains("discord.com", StringComparison.Ordinal) || b == "discord.exe" || a.Contains("discord", StringComparison.Ordinal))
            return "discord";

        if (n.Contains("app.slack.com", StringComparison.Ordinal) || b == "slack.exe" || a.Contains("slack", StringComparison.Ordinal))
            return "slack";

        if (n.Contains("mail.google.com", StringComparison.Ordinal))
            return "gmail";

        if (b is "photoshop.exe" or "photoshopbeta.exe" || a.Contains("photoshop", StringComparison.Ordinal))
            return "photoshop";

        if (b is "lightroom.exe" or "lightroomcc.exe" || a.Contains("lightroom", StringComparison.Ordinal))
            return "lightroom";

        if (b.StartsWith("affinityphoto", StringComparison.Ordinal)
            || (b == "photo.exe" && (a.Contains("affinity", StringComparison.Ordinal) || t.Contains("affinity", StringComparison.Ordinal)))
            || a.Contains("affinity photo", StringComparison.Ordinal))
            return "affinity-photo";

        if (b.StartsWith("gimp", StringComparison.Ordinal) || a.Contains("gimp", StringComparison.Ordinal))
            return "gimp";

        if (b == "paintdotnet.exe" || a.Contains("paint.net", StringComparison.Ordinal))
            return "paintdotnet";

        if (b is "darktable.exe" or "rawtherapee.exe"
            || a.Contains("darktable", StringComparison.Ordinal)
            || a.Contains("rawtherapee", StringComparison.Ordinal))
            return "raw-editor";

        if (b == "capcut.exe" || a.Contains("capcut", StringComparison.Ordinal))
            return "capcut";

        if (b == "afterfx.exe" || a.Contains("after effects", StringComparison.Ordinal))
            return "after-effects";

        if (b == "adobe premiere pro.exe" || a.Contains("premiere pro", StringComparison.Ordinal) || a.Contains("adobe premiere", StringComparison.Ordinal))
            return "premiere-pro";

        if (b == "resolve.exe" || a.Contains("davinci resolve", StringComparison.Ordinal))
            return "davinci-resolve";

        if (b is "kdenlive.exe" or "shotcut.exe" or "clipchamp.exe"
            || a.Contains("kdenlive", StringComparison.Ordinal)
            || a.Contains("shotcut", StringComparison.Ordinal)
            || a.Contains("clipchamp", StringComparison.Ordinal))
            return "video-editor-oss";

        if (b == "blender.exe" || a.Contains("blender", StringComparison.Ordinal))
            return "blender";

        if (b == "unity.exe" || a.Equals("unity", StringComparison.Ordinal) || a.Contains("unity editor", StringComparison.Ordinal))
            return "unity";

        if (b is "unrealeditor.exe" or "ue4editor.exe" || a.Contains("unreal editor", StringComparison.Ordinal) || a.Contains("unreal engine", StringComparison.Ordinal))
            return "unreal";

        if (b is "kicad.exe" or "eeschema.exe" or "pcbnew.exe" or "gerbview.exe" or "pl_editor.exe"
            || a.Contains("kicad", StringComparison.Ordinal)
            || t.Contains("редактор схем", StringComparison.Ordinal)
            || t.Contains("редактор плат", StringComparison.Ordinal))
            return "kicad";

        if (b is "fusion360.exe" or "inventor.exe" or "acad.exe" or "sldworks.exe" or "cnext.exe" or "ugraf.exe" or "xtop.exe" or "rhino.exe" or "freecad.exe" or "openscad.exe"
            || a.Contains("fusion", StringComparison.Ordinal)
            || a.Contains("solidworks", StringComparison.Ordinal)
            || a.Contains("autocad", StringComparison.Ordinal)
            || a.Contains("inventor", StringComparison.Ordinal)
            || a.Contains("catia", StringComparison.Ordinal)
            || a.Contains("freecad", StringComparison.Ordinal)
            || a.Contains("openscad", StringComparison.Ordinal)
            || a.Contains("rhino", StringComparison.Ordinal))
            return "cad";

        if (b == "mspaint.exe" || (a.Equals("paint", StringComparison.Ordinal) && b != "paintdotnet.exe"))
            return "mspaint";

        if (b == "illustrator.exe" || a.Contains("illustrator", StringComparison.Ordinal))
            return "illustrator";

        if (b == "inkscape.exe" || a.Contains("inkscape", StringComparison.Ordinal))
            return "inkscape";

        if (b == "krita.exe" || a.Contains("krita", StringComparison.Ordinal))
            return "krita";

        if (b.StartsWith("affinitydesigner", StringComparison.Ordinal) || b == "designer.exe" || a.Contains("affinity designer", StringComparison.Ordinal))
            return "affinity-designer";

        if (b == "winword.exe" || a.Contains("microsoft word", StringComparison.Ordinal) || a.Equals("word", StringComparison.Ordinal))
            return "word";

        if (b == "excel.exe" || a.Contains("microsoft excel", StringComparison.Ordinal) || a.Equals("excel", StringComparison.Ordinal))
            return "excel";

        if (b == "powerpnt.exe" || a.Contains("powerpoint", StringComparison.Ordinal))
            return "powerpoint";

        if (b == "obsidian.exe" || a.Contains("obsidian", StringComparison.Ordinal))
            return "obsidian";

        if (b is "soffice.bin" or "soffice.exe" or "swriter.exe" or "scalc.exe" or "simpress.exe" || a.Contains("libreoffice", StringComparison.Ordinal))
            return "libreoffice";

        if (b is "fl64.exe" or "fl.exe" || a.Contains("fl studio", StringComparison.Ordinal))
            return "fl-studio";

        if (b.StartsWith("ableton live", StringComparison.Ordinal) || a.Contains("ableton", StringComparison.Ordinal))
            return "ableton";

        if (b == "audacity.exe" || a.Contains("audacity", StringComparison.Ordinal))
            return "audacity";

        if (b == "reaper.exe" || a.Equals("reaper", StringComparison.Ordinal))
            return "reaper";

        if (b == "obs64.exe" || a.Contains("obs studio", StringComparison.Ordinal) || a.Equals("obs", StringComparison.Ordinal))
            return "obs";

        if (b is "code.exe" or "cursor.exe" or "windsurf.exe" or "vscodium.exe"
            || a.Contains("visual studio code", StringComparison.Ordinal) || a.Equals("cursor", StringComparison.Ordinal) || a.Equals("windsurf", StringComparison.Ordinal))
            return "vscode";

        if (b is "rider64.exe" or "pycharm64.exe" or "idea64.exe" or "webstorm64.exe" or "clion64.exe" or "goland64.exe"
            || a.Contains("rider", StringComparison.Ordinal) || a.Contains("pycharm", StringComparison.Ordinal)
            || a.Contains("intellij", StringComparison.Ordinal) || a.Contains("webstorm", StringComparison.Ordinal))
            return "jetbrains";

        if (b is "windowsterminal.exe" or "wt.exe" or "pwsh.exe" or "powershell.exe" || a.Contains("windows terminal", StringComparison.Ordinal))
            return "terminal";

        if (b == "explorer.exe" || a.Contains("file explorer", StringComparison.Ordinal))
            return "explorer";

        if (b is "steam.exe" or "epicgameslauncher.exe" or "robloxplayerbeta.exe" or "minecraft.windows.exe"
            or "cs2.exe" or "dota2.exe" or "eldenring.exe" or "cyberpunk2077.exe" or "gta5.exe"
            or "factorio.exe" or "terraria.exe" or "genshinimpact.exe" or "stardew valley.exe"
            || b.StartsWith("valorant", StringComparison.Ordinal)
            || (b == "javaw.exe" && t.Contains("minecraft", StringComparison.Ordinal)))
            return "game";

        // Generic browser fallback MUST stay last so specific web apps always win.
        if (b is "chrome.exe" or "msedge.exe" or "brave.exe" or "firefox.exe" or "vivaldi.exe" or "opera.exe" or "arc.exe" or "comet.exe")
            return "browser";

        return "";
    }

    /// <summary>Returns concise, high-signal pro workflow rules for the active app/site, or empty list.</summary>
    public static IReadOnlyList<string> RulesFor(string? app, string? bundle, string? title = null, string? nativeContext = null) =>
        DetectProfileKey(app, bundle, title, nativeContext) switch
        {
            "photoshop" => PhotoshopRules,
            "lightroom" => LightroomRules,
            "affinity-photo" => AffinityPhotoRules,
            "gimp" => GimpRules,
            "paintdotnet" => PaintDotNetRules,
            "photopea" => PhotopeaRules,
            "raw-editor" => RawEditorRules,
            "capcut" => CapCutRules,
            "after-effects" => AfterEffectsRules,
            "premiere-pro" => PremiereProRules,
            "davinci-resolve" => DaVinciResolveRules,
            "video-editor-oss" => VideoEditorOssRules,
            "blender" => BlenderRules,
            "unity" => UnityRules,
            "unreal" => UnrealRules,
            "kicad" => KiCadRules,
            "cad" => CadRules,
            "mspaint" => MsPaintRules,
            "illustrator" => IllustratorRules,
            "artcraft" => ArtCraftRules,
            "canva" => CanvaRules,
            "inkscape" => InkscapeRules,
            "krita" => KritaRules,
            "affinity-designer" => AffinityDesignerRules,
            "figma" => FigmaRules,
            "word" => WordRules,
            "excel" => ExcelRules,
            "powerpoint" => PowerPointRules,
            "google-workspace" => GoogleWorkspaceRules,
            "notion" => NotionRules,
            "obsidian" => ObsidianRules,
            "libreoffice" => LibreOfficeRules,
            "google-flow" => GoogleFlowRules,
            "higgsfield" => HiggsfieldRules,
            "elevenlabs" => ElevenLabsRules,
            "kling-ai" => KlingAiRules,
            "ai-studio" => AiStudioRules,
            "chess" => ChessRules,
            "fl-studio" => FlStudioRules,
            "ableton" => AbletonRules,
            "audacity" => AudacityRules,
            "reaper" => ReaperRules,
            "obs" => ObsRules,
            "vscode" => VsCodeRules,
            "jetbrains" => JetBrainsRules,
            "terminal" => TerminalRules,
            "telegram" => TelegramRules,
            "discord" => DiscordRules,
            "slack" => SlackRules,
            "gmail" => GmailRules,
            "explorer" => ExplorerRules,
            "game" => GameRules,
            "browser" => BrowserRules,
            _ => Array.Empty<string>(),
        };

    /// <summary>Merges owner-taught rules (highest priority) with built-in pro rules, deduplicating case-insensitively.</summary>
    public static IReadOnlyList<string> MergePlaybooks(IReadOnlyList<string> userRules, IReadOnlyList<string> builtInRules, int max = 14)
    {
        if (max <= 0) return Array.Empty<string>();
        var merged = new List<string>(Math.Min(max, userRules.Count + builtInRules.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in userRules)
        {
            var trimmed = r?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !seen.Add(trimmed)) continue;
            merged.Add(trimmed);
            if (merged.Count >= max) return merged;
        }
        foreach (var r in builtInRules)
        {
            var trimmed = r?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !seen.Add(trimmed)) continue;
            merged.Add(trimmed);
            if (merged.Count >= max) return merged;
        }
        return merged;
    }
}
