# 0001: Native Avalonia desktop app

- **Status:** Accepted
- **Date:** 2026-12-02 (owner)

## Context

The owner wants a lighter replacement for the parts of JetBrains DataGrip they use, on Windows,
macOS and Linux. Options considered in the originating discussion: Avalonia with AvaloniaEdit and
DataGrid; a .NET backend with Monaco in a webview (Photino); a VS Code extension with a .NET
sidecar; Rust (Tauri). .NET MAUI (no official Linux), Electron (weight) and Uno (smaller desktop
control ecosystem) were ruled out.

## Decision

Build a native Avalonia desktop application in C#.

## Consequences

- One Skia-rendered UI that behaves the same on all three OSes, with fast startup and low memory.
- The editor is AvaloniaEdit, which is less capable than Monaco: completion UI, signature help and
  diagnostics are ours to build.
- The results grid and completion engine are ours, which is also where the performance advantage
  comes from.
- Paid Avalonia Accelerate components (TreeDataGrid, WebView) are not used.
