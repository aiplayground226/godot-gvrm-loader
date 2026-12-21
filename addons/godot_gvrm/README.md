# Godot GVRM Animated Splat Loader

**Ben RandomJoe / AI Playground LLC, assisted by Grok**

This add-on lets Godot 4.8 load animated Gaussian-splat avatars saved as
`.gvrm` files (the "Gaussian VRM" format written by PoCoRA). A `.gvrm` file
holds a human-shaped VRM 1.0 skeleton plus a cloud of tiny coloured splats
(often 50,000 to 100,000 of them). The add-on ties every splat to the bones it
belongs to and moves them on the graphics card every frame, so the avatar can
stand, dance or follow a Mixamo animation inside Godot.

It works with all three Godot renderers: Forward+, Mobile and Compatibility.

## Getting a .gvrm avatar

No avatar is included in this repository. You can make a `.gvrm` from a photo
or a Gaussian-splat scan with **PoCoRA**: https://gvrm.dev/pocora

Sample avatars published by the Gaussian-VRM / gvrm authors are linked from
their projects, but check the licence of any avatar before you share it.

## What is included

- **The add-on** in `addons/godot_gvrm/`:
  - `GvrmAvatar`: a node you drop into any 3D scene. Set its **Gvrm Path** to a
    `.gvrm` file and, if you like, its **Motion Path** to a Mixamo `.fbx`
    (or `.vrma`) animation. Play, Loop and Speed are in the inspector.
  - **Editor plugin** (`GvrmEditorPlugin.cs`): turns on the importer below.
  - **.gvrm importer** (`GvrmImportPlugin.cs`): Godot treats every `.gvrm`
    file as a scene. Drag it from the FileSystem dock into a 3D scene, or
    double-click it, and you get a `GvrmAvatar` that loads that file. In the
    Import dock you can give it a motion file and choose autoplay.
- **A demo** in `demo/demo.tscn`: shows one avatar, with
  - an orbit camera (drag with the left mouse button to turn, mouse wheel to zoom),
  - an **Animation** picker (bind pose as scanned, dance, T-pose, arms raised),
  - a Play switch and a time slider to scrub through the dance.

  The demo loads the first `.gvrm` file it finds in `test_assets/`. Put your
  own `.gvrm` there. `test_assets/dance.fbx` is the small hand-made dance
  loop from the MIT-licensed naruya/gvrm project.
- **Tests** in `tests/`: pass/fail checks (`test_runner.tscn`, which expects
  `test_assets/avatar.gvrm`), an import check (`import_check.tscn`) and a
  frame-rate measurement (`fps_bench.tscn`).

## How to use it in your own project

1. Copy the folder `addons/godot_gvrm/` into your Godot 4.8 project (the C#
   / .NET edition of Godot is needed).
2. Open **Project > Project Settings > Plugins** and tick **Godot GVRM
   Animated Splat Loader**. (In this project it is already on.)
3. Copy your `.gvrm` file into the project. Godot imports it by itself.
4. Drag the `.gvrm` from the FileSystem dock into a 3D scene (or onto the
   Scene panel). Add a camera, then run the scene.

Or add a `GvrmAvatar` node yourself and fill in **Gvrm Path** in the inspector.

## Running the demo

1. Put a `.gvrm` file into `test_assets/`.
2. Open `demo/demo.tscn` and press **Run Current Scene** (F6).

To save a picture of the demo from the command line:

    godot --path . res://demo/demo.tscn -- --shot=demo.png --anim=1 --yaw=70 --seek=0.5

`--anim` picks the animation (0 bind, 1 dance, 2 T-pose, 3 arms raised),
`--yaw` turns the camera in degrees, `--seek` freezes the dance at that
second, and `--gvrm=` picks a specific `.gvrm` file.

## Tested renderers

All checks passed on Forward+, Mobile and Compatibility (OpenGL) on an
RTX 5090 with Godot 4.8 .NET:

- parsing, skeleton and helper bones
- still drawing, bone skinning and dance animation
- drag-and-drop of a `.gvrm` into a scene in the editor
- imported `.gvrm` scene opens and shows the avatar

Side-by-side comparisons against the PoCoRA web player (three-gvrm) matched
closely: silhouette overlap about 95 to 98 percent, average colour difference
about 1 to 2 out of 255.

In the demo the avatar holds a steady 60 fps (the screen refresh limit) on all
three renderers, and about 200 fps with the limit turned off.

## iPhone / iPad (iOS)

Not built or tested yet. iOS builds need a Mac with Xcode, so an iOS build
will be done later on a rented cloud Mac. The Mobile renderer, which iOS uses,
already passes the tests on the PC.

## Known points

- Older `.gvrm` files (version 1 or 2, which start with "PK") are not
  supported. Version 3.0 files are.
- The splats are sorted on the processor each frame, which keeps the add-on
  working on every renderer but costs some speed with many avatars on screen.

## License and credits

MIT License. See `LICENSE`, which also keeps the required notices of the
MIT-licensed projects this add-on builds on: Godot Gaussian Splatting
(Copyright (c) 2026 ReconWorldLab) and naruya's gvrm and gaussian-vrm
(Copyright (c) 2026 Naruya Kondo, Copyright (c) 2025 naruya).

Copyright (c) 2026 Ben RandomJoe / AI Playground LLC, assisted by Grok.
