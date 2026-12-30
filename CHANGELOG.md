# Changelog

## 1.16.0

### Fixed

- **Unused types of one hierarchy are now removed together.** Under *Unused code (C# and VB)*, two children of the same parent that override the same member kept each other: the search for one returned the uses of the other. A parent that called its own abstract member in its constructor also kept all its children.
  - A use now counts only for the type it binds to. Calling `Valor` of `ClaseC` is not a use of `ClaseB`, and `x.Clear()` with `x As ClaseA` is a use of `ClaseA` only.
  - The types joined by `Inherits` / `Implements`, at every level, are evaluated together. If nothing uses them, the parent (or the interface) and all its children go in the same cycle. If only one child is used, it and its parent stay and the other children go. If only the parent is used, the children nobody names go.
  - If the removal breaks the build, the whole group is undone.
  - *Protect types that inherit or implement an interface* still keeps every child while it is on. No new options.

### Changed

- **Unused inherited members are now removed, as a whole group.** `override`, `abstract` and `virtual` methods, properties, indexers and events (`Overrides`, `MustOverride`, `Overridable` in VB), interface members and their implementations used to be kept always. Now the member, all its overrides and all its implementations, at every level and in every project, go together in one cycle when none of them is used.
  - Interface implementations count in every form: implicit, explicit, VB `Implements` with another name or with several interfaces, and a base-class member that implements the interface of a derived class.
  - A call through the parent or the interface (`x.Clear()` with `x As ClaseA`) keeps the whole group. A `MyBase.Clear()` inside an override of the group does not count.
  - The whole group stays if any of its members is protected (attribute, name in markup or in a string…), is in a file that is not selected or has compile errors, or has an access level that is not checked.
  - Groups that start in .NET or in a library are never touched: `ToString`, `IDisposable.Dispose`, overrides of `Page` or `Exception` members.
  - Methods follow *Remove unused methods*; properties, indexers and events follow *Remove unused members*. Fields and constants do not change.
- **A leftover `using` / `Imports` no longer keeps the last type of a namespace.** If the last type of a namespace is unused and the only files that import that namespace are selected files that no longer use anything from it, the type goes and those `using` / `Imports` go with it, in the same cycle. Imports in files that are not selected, aliases, `global using` and VB project imports still keep the type.

## 1.15.0

### Changed

- **Names now protect code only in the projects that can use it.** Under *Unused code (C# and VB)*, a name in markup, in a string, in inactive `#if` code, in a `cref` or as a generic argument used to protect any element with that name anywhere in the solution. Now it counts only in the element's own project and in the projects that depend on it, directly or not (by project reference or by DLL reference).
  - Example: an unused class `Widget` in `Module.Entities` is now removed even if the word `Widget` appears in a page of another module that does not reference that project.
  - A project that writes the full name of the type (`Namespace.Type`, as in `Type.GetType("App.Plugin")` or a `web.config` entry) still keeps it, even without a reference.
  - A markup file counts for the project whose folder contains it (the deepest one when folders are nested). A file linked to several projects uses all of their scopes.
  - No new options: the settings and their defaults are the same.

## 1.14.0

### Changed

- **The protections now also apply to types.** Under *Unused code (C# and VB)*, four protections used to keep types no matter what: *names referenced from markup*, *framework entry points*, *elements with attributes* and *names used in strings*. Now each one keeps a type only while it is checked, as it already did for methods and members.
  - Nothing changes if you never unchecked them: all of them are still on by default.
  - With *Protect elements with attributes* off, an unused class goes with all its content even if it or its members have attributes. This can remove test classes, `<Serializable>` classes and classes mapped by attributes that are only used through reflection.
  - The protections are independent: if another active protection covers the type, it stays.
  - Still always kept: types with `Main`, types named in a `cref` or in inactive `#if` code, and types used from outside (the type, a nested type or any member).
  - Properties of a DTO named in markup stay protected even with *Protect names referenced from markup* off.

## 1.13.0

### New

- **Cleanup of what is left empty**, two new options at the end of *Unused code (C# and VB)*, both **on by default**. Like the rest of the section, they only run with the main switch on.
  - **If you already have the main switch on, both cleanups are active as soon as you update.** Uncheck them in Tools → Options → CodeSweep → *Unused code* if you do not want them.
  - **Remove empty namespaces**: removes C# `namespace X { }` / `namespace X;` and VB `Namespace X … End Namespace` blocks with nothing inside. This covers the ones left empty after removing their last type and the ones that were already empty. Kept when they hold `#if` code, other directives, comments or a C# `extern alias`, and when they are the last declaration of a namespace that a file or the VB project imports. Same compile check as the other removals.
  - **Delete empty files (asks first)**: after the cleanup, one dialog lists the selected files left with nothing useful (only `using` / `Imports`, VB `Option` statements or the license header) and asks before deleting them, with **No** as the default.
    - No or Cancel keeps the files and the rest of the cleanup. Yes sends them to the Recycle Bin and removes them from their project through Visual Studio: a classic `.vbproj` / `.csproj` loses its `<Compile Include>` and is saved.
    - Never deleted: generated, `.Designer` or code-behind files, files with dependent files, linked files, read-only files, files with unsaved changes, files that were not selected, and files the solution needs to build.
    - The cleanup on save never deletes files nor asks.
  - The summary shows how many empty namespaces were removed and which files were deleted.
- Constructors are still never removed on their own, even without references; they only go with their whole class.

## 1.12.0

### New

- **Remove unused code** (C# and VB, off by default): removes what nothing in the solution references. Tools → Options → CodeSweep → *Unused code*. When in doubt, nothing is removed.
  - A main switch, *Unused code (C# and VB)*, first in the section. When it is off, the other options show disabled and nothing in the section is removed, even if it is checked.
  - **Turn the main switch on once**, even if *Remove unused methods* was already checked: until then nothing is removed.
  - What to remove: **methods**, **members** (fields, constants, properties, indexers, events) and **types** (classes, structs, records, VB modules, interfaces, enums, delegates).
  - Dead code inside methods, three independent checks: **unreachable code** (after `return`, `throw`, `break` or `continue`), **unused local functions** (C#) and **unused labels**. They do not use the access levels or protections.
  - Shared access levels, one checkbox each: private and private protected on by default; internal, protected, protected internal and public off. Effective access counts (a public method of a private nested class is private).
  - Shared protections, all on by default: names in markup (XAML, Web Forms, Razor, Ribbon XML), event handlers (including VB `Handles`), naming conventions (`Page_Load`, `Application_Start`, `OnGet`, `ShouldSerializeX`…), framework entry points (controllers, hubs, Razor pages, Blazor components, Web Forms pages, Unity messages), attributed code, names used in strings, and types that inherit or implement an interface.
  - Never removes constructors, enum values, parameters (including record positional parameters), operators, conversions, finalizers, override, abstract, virtual, extern or partial members, interface implementations, `Main`, pattern methods, or names used in inactive `#if` code or in a `cref`.
  - Members: assignments, object initializers and `nameof` count as uses. In `int a, b, c;` only the unused variable goes. Fields whose initializer runs code, stored members of structs and `[StructLayout]` types, and properties of data types (serialization or EF attributes, `DbSet<T>`, records, DTOs, data binding) stay.
  - Types: a partial type goes only if all its parts are in the selected files and none is generated. The type with `Main`, `Startup`, controllers, hubs, pages, components, tests, and types named in markup, strings, attributes or `#if` stay. The last type of an imported namespace stays. Files are never deleted: the summary lists the files left without types.
  - Runs first, as a single step over all the selected files, and repeats until nothing is left to remove: a chain spread over several files (a class that uses a method that uses a field) goes in one run. Only the selected files change; a file with compile errors keeps its code.
  - Every cycle is compiled in memory, including dependent projects and files that were not selected. A removal that adds a compile error is undone and kept for the rest of the run; a cycle whose cause cannot be found is discarded. A result with new errors is never applied. Code inside an `#if` … `#endif` block is never removed, since it depends on the build configuration.
  - *Remove dead code inside methods* is no longer in the Roslyn section: whoever used it must turn on the main switch and check the three new dead-code options.
- **`.props` files** (`Directory.Build.props`, `Directory.Packages.props`…) are formatted with the XML / Config group.
- **ScriptDOM 180.154** (was 180.117), with its two new T-SQL options: *Indent JOIN clause* (`indent_join_clause`, on by default) and *New line before SELECT columns* (`new_line_before_select_elements_list`, off by default). The defaults match the previous behavior.

### Fixed

- CodeSweep did not load in some SSMS 22 versions (seen in 22.8): `SetSite failed` with `MissingMethodException`. CodeSweep no longer ships `Microsoft.Extensions.DependencyInjection`, whose version had to match the one in each Visual Studio and SSMS version.
- *Regenerate Web Forms designer*: when Visual Studio does not enable *Convert to Web Application* for the changed files (Visual Studio 2026), the file is skipped with a note in Output → CodeSweep instead of a failure in the summary.
- *Regenerate Web Forms designer*: the .designer.cs is now regenerated when it is out of date with the markup, even if the formatting did not change the .aspx / .ascx / .master.

## 1.11.4

### New

- **Progress dialog with Cancel**: long cleanups show the Visual Studio wait dialog, with the current file and a Cancel button. Files already cleaned stay cleaned.

### Fixed

- `.sql` files open in the editor were not cleaned since 1.11.3; only closed files were.
- The *CodeSweep Summary* was never shown at the end of a cleanup, and the status bar progress could get stuck.

## 1.11.3

### Changed

- **T-SQL**: `.sql` files are cleaned in parallel, like C# and VB.

## 1.11.2

### New

- **Open Folder** (File → Open → Folder, no solution): every command now works.
  - **Cleanup All Code** cleans the files of the open folder, skipping `bin`, `obj`, `node_modules` and folders that start with a dot.
  - **Cleanup Selected Code** is available in the Folder View context menu, for files, folders and the root folder.
  - C# and VB files that belong to no project are cleaned too. Without a project there are no references, so unused `using` / `Imports` and unused local variables are left alone.
- **SSMS**: the CodeSweep menu is also in the context menu of the query editor.

### Changed

- The *Cleanup All Code* confirmation and progress texts no longer mention only the solution.

## 1.10.0

### New

- **SQL Server Management Studio 22.7+**: CodeSweep now installs in SSMS too. Download it from [GitHub Releases](https://github.com/YelcoBot/CodeSweep/releases) (the Visual Studio Marketplace doesn't accept SSMS packages). In SSMS it only cleans `.sql` files, and Tools → Options hides the other languages.
- **T-SQL formatting** with ScriptDOM 180.117, the engine behind the SSMS formatter, in the background and without opening files.
  - It always uses its own ScriptDOM, even inside SSMS (which ships an older one).
  - 58 formatter options. Each value comes from `.editorconfig` `[*.sql]` (same keys as SSMS) → the product's own options (SSMS *SQL Formatter*) → CodeSweep's options.
  - CodeSweep only shows the options the product doesn't have: all 58 in Visual Studio, only the missing ones in SSMS.
  - Scripts with syntax errors or SQLCMD are not formatted; a result that would lose comments is discarded.
  - Open files (including unsaved SSMS query windows) are changed in the editor; closed files are saved with their original encoding.
- **VB**: removes unused `Imports` and local variables, and sorts `Imports`, like C#.
- **Rules for every file type**, in Roslyn and in the editor: consecutive blank lines (configurable maximum), blank lines at the start and end of the file, trailing whitespace, exactly one final newline. JS/TS template strings, SQL strings, `<pre>`, `<textarea>`, `<script>` and CDATA are never touched.
- **C# and VB rules**:
  - On by default: blank lines after opening and before closing a block, after attributes and between chained calls; a blank line between members, before single-line comments and after `using` / `Imports`; remove empty regions.
  - Off by default: blank lines around regions and before each `case`, remove all regions, name the `#endregion`, reorganize members, uniform accessors, wrap comments, space after `//` and `'`.
- **Markup rules**: remove blank lines right inside a tag and empty `<!-- -->` comments.
- **Tools → Options** reorganized by section (Roslyn, Whitespace, SQL, SQL formatter, C# and VB, Markup, File Types), in English and Spanish.

### Changed

- The *Remove consecutive blank lines* option moved to the **Whitespace** section. If you had turned it off, turn it off again.
