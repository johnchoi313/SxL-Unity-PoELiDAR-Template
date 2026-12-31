# PoE LiDAR · Spatial Experience Design Lab

Start a room-scale installation in the MM127 lab with Unity **6000.7.1f1** and the **Built-in Render Pipeline**. This starter includes the reconstructed room, baked lighting and a fullscreen Game view. LiDAR input and device calibration are left for your installation.

For sensor setup, see the [Better PoE LiDAR F1 Middleware repository](https://github.com/johnchoi313/Better_PoELiDAR_F1_Middleware).

## First run

1. Choose **Use this template** on GitHub and clone your new repository.
2. Add the repository root to Unity Hub. Open it in Unity 6000.7.1f1 and let the initial asset import finish.
3. Open [MM127](Assets/MM127/MM127.unity) and press Play. The lab should appear with its baked lighting. This is also the first enabled build scene.
4. Press **F11** to toggle the borderless Game view in the Editor. The command is also under **Tools → FullScreenF11**.

## Work with the room

The [scene](Assets/MM127/MM127.unity) includes the camera, ceiling lighting and light probes. Keep the [lighting data](Assets/MM127/MM127/) alongside the scene. The prefab alone does not carry the bake.

The folding tables, chairs, stools, portable stands, floor fan and plinth can move without rebaking. After moving fixed equipment or changing the lighting, open **Window → Rendering → Lighting** and generate lighting again.

Use the room as a visual reference. Measure the physical setup and align your sensor coordinates before mapping LiDAR returns into the scene.

## License

[MIT](LICENSE) · [FullScreenF11 license](Assets/FullScreenF11/LICENSE.txt)
