# Revit MCP - Tool Reference (v1.1)

Total tools in code: **76**. With default settings **75** are exposed (`csharp_execute` is off unless `EnableCSharpScript` = true).

Every tool accepts an optional `document` argument (title or path of an open document). Write/Manual tools also accept `requestId` (idempotency key for retries).

**Mode**: Read = no transaction; Write = wrapped in one Transaction (one Undo step); Manual = manages its own transactions or has side effects outside the model.  
**Batch**: whether the tool may be used inside `tools_batch`.

Units in curated tools: lengths **mm**, angles **degrees**, areas **m2**, volumes **m3**. The `api_*` tools and `csharp_execute` use Revit internal units (feet, radians).

## Document

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `revit_app_info` | Read | yes | Revit application info (version, build, language, user) and the list of open documents. |
| `doc_info` | Read | yes | Information about the target document: path, worksharing/central model, units, active view, phases and Project Information parameters. |
| `doc_open` | Manual | no | Open a Revit file (.rvt/.rfa). activate=true opens it in the UI and makes it active; false opens it in the background. |
| `doc_close` | Manual | no | Close an open (non-active) document by title. |
| `doc_save` | Manual | no | Save the document. If 'path' is given, Save As to that path. |
| `doc_sync_with_central` | Manual | no | Synchronize a workshared document with central. |
| `doc_warnings` | Read | yes | List model warnings (Review Warnings) with the failing element ids, grouped by type. |
| `selection_get` | Read | yes | Get the elements currently selected in the Revit UI (active document). |
| `selection_set` | Read | yes | Select elements in the Revit UI (replaces the current selection). Optionally zoom to them. |

## Query

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `elements_query` | Read | yes | Find elements with filters (category, class, level, view, family/type name, parameter conditions). Returns summaries, optional parameter values, and paging. Use countOnly for statistics. |
| `element_get` | Read | yes | Full details of elements: location, bounding box, workset, host, phase, and all instance (optionally type) parameters. Request at most ~20 ids per call. |
| `element_types_list` | Read | yes | List element types (family symbols / system types) e.g. wall types, door types, duct types. Use the returned ids for creation or change-type tools. |
| `categories_list` | Read | yes | List document categories with BuiltInCategory names, type (Model/Annotation/AnalyticalModel/Internal) and optional element counts. |

## Parameters

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `element_get_parameters` | Read | yes | Read parameters of elements. Optionally only selected names, and type parameters. |
| `element_set_parameters` | Write | yes | Set parameter values. Either 'items' (per element) or 'ids'+'name'+'value' (same value on many elements). Numbers use Revit internal units unless 'unit' is given (mm, m, m2, m3, deg...). Strings for numeric parameters are parsed like the Revit UI (project units, e.g. "3000" or "3000 mm"). Set onType=true to write the element type's parameter. Failures are reported per item; successful items are committed. |
| `project_parameters_list` | Read | yes | List project and shared parameters bound to categories (instance/type binding, data type, group, GUID). |

## Modify

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `elements_delete` | Write | yes | Delete elements (dependent elements are deleted too). Returns all deleted ids. |
| `elements_move` | Write | yes | Move elements by a vector in millimetres. |
| `elements_copy` | Write | yes | Copy elements by a vector (mm). 'count' > 1 creates an array of copies, each offset by vector x n. |
| `elements_rotate` | Write | yes | Rotate elements about a vertical (or given) axis through 'center' (mm). Default centre = bounding-box centre of the elements. |
| `elements_mirror` | Write | yes | Mirror elements about a plane given by an origin (mm) and normal. copy=true keeps the originals. |
| `element_change_type` | Write | yes | Change the type of elements (e.g. swap wall type, door type). |
| `elements_pin` | Write | yes | Pin or unpin elements. |
| `elements_join_geometry` | Write | yes | Join, unjoin or switch join order of geometry between element A and elements B. |
| `elements_set_workset` | Write | yes | Move elements to a user workset (by id or name). Workshared models only. |

## Create

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `level_create` | Write | yes | Create a level at an elevation (mm). Optionally create its floor plan view. |
| `grid_create` | Write | yes | Create a straight grid line between two points (mm). |
| `wall_create` | Write | yes | Create straight walls along a polyline (points in mm, z ignored). closed=true joins the last point to the first. |
| `floor_create` | Write | yes | Create a floor from a closed boundary polygon (points in mm, z ignored). |
| `family_instance_place` | Write | yes | Place a family instance. Hosted families (doors/windows) need hostId (e.g. a wall); level/point-based families (equipment, furniture, columns) need a point and level; view-based families (detail items, annotations) are placed in viewId / the active view. Face-, work-plane- and curve-based families are not supported here - use api_invoke with doc.Create.NewFamilyInstance. |
| `room_create` | Write | yes | Create (place) a room on a level at a plan point (mm). |
| `text_note_create` | Write | yes | Create a text note in a view. |
| `detail_lines_create` | Write | yes | Draw detail lines (polyline) in a 2D view (plan, section, elevation, drafting, legend). Points (mm) are projected onto the view plane. |
| `tags_create` | Write | yes | Tag elements by category in a view (requires the tag family for that category to be loaded). |

## Views

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `views_list` | Read | yes | List views (plans, sections, 3D, schedules, sheets, legends...) with level, scale, template and sheet placement. |
| `view_create_plan` | Write | yes | Create a floor, ceiling or structural plan view for a level. (Area plans need an area scheme: use api_invoke ViewPlan.CreateAreaPlan.) |
| `view_create_3d` | Write | yes | Create an isometric 3D view, optionally with a section box around given elements. |
| `view_create_section` | Write | yes | Create a section view along a plan line (start->end, mm). The view looks perpendicular to the line; use flip to look the other way. |
| `view_duplicate` | Write | yes | Duplicate a view. |
| `view_set_active` | Read | yes | Open/activate a view in the Revit UI (active document). |
| `view_apply_template` | Write | yes | Assign (or remove with templateId = -1) a view template on views. |
| `view_visibility` | Write | yes | Hide/isolate/unhide elements or categories in a view. Temporary modes match the sunglasses (Temporary Hide/Isolate). |
| `view_override_graphics` | Write | yes | Override element (or category) graphics in a view: colour (lines + solid surface fill), line weight, transparency, halftone. reset=true clears overrides. |
| `view_zoom_to_elements` | Read | yes | Zoom the UI to show elements (switches view if needed). Active document only. |
| `view_filters_list` | Read | yes | List view filters (ParameterFilterElement / SelectionFilterElement) and which views use them. |

## Sheets & Schedules

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `sheets_list` | Read | yes | List sheets with number, name and placed views. |
| `sheet_create` | Write | yes | Create a sheet. Title block defaults to the first loaded title block type. |
| `sheet_place_view` | Write | yes | Place a view (or schedule) on a sheet. Point is in sheet coordinates (mm); default = sheet centre. |
| `schedules_list` | Read | yes | List schedules (excluding revision schedules on title blocks). |
| `schedule_get_data` | Read | yes | Read the displayed table of a schedule (header + body cells as text), with paging. |
| `schedule_create` | Write | yes | Create a schedule for a category with the given field names (as shown in the Revit Fields dialog). |

## Project

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `levels_list` | Read | yes | List levels with elevations (mm). |
| `grids_list` | Read | yes | List grids with end points (mm). |
| `rooms_list` | Read | yes | List rooms with number, name, level, area (m2), perimeter (mm), volume (m3) and placement status. |
| `worksets_list` | Read | yes | List user worksets (open/editable/owner/active). |
| `links_list` | Read | yes | List Revit links (types and instances, path, load status) and linked/imported CAD. |
| `materials_list` | Read | yes | List materials (name, class, colour, transparency). |
| `families_list` | Read | yes | List loadable families and their types (symbol ids) - filter by category or name. |
| `family_load` | Write | yes | Load a family (.rfa) from disk. overwrite=true reloads and overwrites parameter values if it already exists. |

## Export

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `export_ifc` | Manual | no | Export the model (or the elements visible in a view) to IFC. |
| `export_dwg` | Manual | no | Export views/sheets to DWG. Optionally use a named export setup. |
| `export_pdf` | Manual | no | Export views/sheets to PDF (native Revit PDF exporter). |
| `export_nwc` | Manual | no | Export to Navisworks NWC (requires the Navisworks NWC exporter for Revit 2026 to be installed). |
| `export_image` | Manual | no | Export views/sheets to image files (PNG default). |

## Analysis

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `element_geometry` | Read | yes | Geometry summary per element: solid count, volume (m3), surface area (m2), face count, bounding box. |
| `clash_detect` | Read | yes | Quick clash check inside the current model (links are not included) between set A and set B. mode=geometry uses solid intersection (ElementIntersectsElementFilter); mode=bbox uses bounding boxes (faster, rougher). toleranceMm expands boxes for clearance checks. 'point' is the centre of the overlap of the two bounding boxes (approximate). For full coordination use Navisworks. |
| `model_statistics` | Read | yes | Model health overview: element counts by category, families, views, sheets, warnings, links, file size. |

## API (reflection)

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `api_search_types` | Read | yes | Search all public Revit API types (classes, enums, interfaces) by name/namespace/base type. |
| `api_describe_type` | Read | yes | Describe a Revit API type: constructors, methods (signatures), properties (get/set, static), fields and enum values. |
| `api_get` | Read | yes | Read a property/field (or zero-arg method with '()') from an object or static type. 'path' may be dotted, e.g. "ActiveView.Name", "Settings.Categories", "GetWorksetTable().GetActiveWorksetId()", "Items[0]". Empty path returns the object itself. Values are in Revit internal units (feet, radians). |
| `api_set` | Manual | yes | Set a property or field on an object (or static). Value is converted from JSON (numbers in internal units; ElementId as integer; XYZ as [x,y,z] feet; enums by name; "$hN" handles). |
| `api_invoke` | Manual | yes | Invoke any Revit API method (instance or static) with JSON arguments. Overloads are scored by argument compatibility; if several tie, pass argTypes. Revit internal units (feet, radians). Elements: pass the element id. Examples: {target:"$doc", method:"GetElement", args:[12345]}; {typeName:"ElementTransformUtils", method:"MoveElements", args:["$doc", [1,2], [1,0,0]], transaction:true}; {typeName:"Wall", method:"Create", args:["$doc", "$h5", 339, 311, 10, 0, false, false], argTypes:["Document","Curve","ElementId","ElementId","double","double","bool","bool"], transaction:"Create wall"}. Use api_construct + handles for complex arguments (Line, CurveLoop, options objects). |
| `api_construct` | Manual | yes | Create a new instance of a Revit API type via its public constructor (e.g. XYZ, FilteredElementCollector, IFCExportOptions, OverrideGraphicSettings). Returns a handle. |
| `api_handles` | Read | yes | Manage object handles created by the API tools: list, release specific handles, or clear all. |

## Scripting

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `csharp_execute` | Manual | yes | Compile and run C# against the full Revit 2026 API (Roslyn script, NOT sandboxed). Globals: uiapp, uidoc, doc, app, vars (per-document dictionary), Print(obj), Mm(mm)->feet, ToMm(feet). The value of the last expression (or 'return x;') is returned as JSON. 'await' is not allowed (the script runs on the Revit UI thread). Set 'transaction' to wrap the script in a Transaction; otherwise create your own. Example: return new FilteredElementCollector(doc).OfClass(typeof(Wall)).Count(); |

## Batch

| Tool | Mode | Batch | Description |
|---|---|---|---|
| `tools_batch` | Manual | no | Run several tools in sequence inside one TransactionGroup, so the whole batch is a single Undo step. atomic=true (default) rolls everything back if any step fails. Allowed: read and model-editing tools, api_* and csharp_execute. Not allowed: doc_open/close/save/sync, exports and tools_batch itself (they cannot run inside a TransactionGroup or cannot be undone). |
