# Contributing to OmoriSandbox

The README's Contributing section covers bug reports, feature requests and pull requests. This page covers setting up your editor for code contributions.

## Requirements

- The .NET version of Godot 4.8, with its export templates.
- The .NET 10 SDK.
- Visual Studio 2026 or greater, JetBrains Rider, or VS Code.
- Android exports need the Android SDK and a Java JDK, which Godot 4.8 can set up for you (see Godot's [Exporting for Android](https://docs.godotengine.org/en/stable/tutorials/export/exporting_for_android.html)).
- iOS exports only work on a Mac with Xcode (see Godot's [Exporting for iOS](https://docs.godotengine.org/en/stable/tutorials/export/exporting_for_ios.html)).

## Editing C# files

Godot's built-in script editor rewrites a file's indentation when it saves it. This repository mixes tab-indented and space-indented C# files, so saving a `.cs` file from inside Godot can change every line of it and bury your real changes when viewing the diff. 

- It is highly recommended that you edit C# in an external editor or IDE, such as Visual Studio, Rider or VS Code. In Godot, set **Editor Settings -> Dotnet -> Editor -> External Editor** so that scripts open there.
- If you do edit C# inside Godot, turn off **Editor Settings -> Text Editor -> Behavior -> Files -> Convert Indent on Save** and **Trim Trailing Whitespace on Save** to prevent the Godot editor from messing with whitespace.
- Before you push, drop whitespace-only changes. The `git diff -w` command shows your real changes, and `git add -p` lets you stage only those changes.
