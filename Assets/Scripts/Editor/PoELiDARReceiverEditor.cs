using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(PoELiDARReceiver))]
public sealed class PoELiDARReceiverEditor : Editor
{
    private bool expanded = true;

    private bool showLidars = true;
    private bool showBounds = true;

    public override bool RequiresConstantRepaint()
    {
        return Application.isPlaying;
    }

    // Display the geometry separately so it stays visible when the blob list is empty.
    private void DrawGeometry(PoELiDARReceiver receiver)
    {
        EditorGUILayout.Space();
        showLidars = EditorGUILayout.Foldout(showLidars, "LiDARs (" + receiver.Lidars.Count + ")", true, EditorStyles.foldoutHeader);

        if (showLidars)
        {
            foreach (PoELiDARReceiver.Lidar lidar in receiver.Lidars)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField($"LiDAR {lidar.lidarnum}     {lidar.rotation:0.###}°");
                    EditorGUILayout.LabelField($"X  {lidar.x:0.#####} m     Y  {lidar.y:0.#####} m");
                }
            }
        }

        showBounds = EditorGUILayout.Foldout(showBounds, "Bounds", true, EditorStyles.foldoutHeader);
        if (showBounds)
        {
            PoELiDARReceiver.BoxBounds box = receiver.Bounds;
            if (box.width > 0 && box.length > 0)
            {
                EditorGUILayout.LabelField($"X    {box.minX:0.#####} to {box.maxX:0.#####} m");
                EditorGUILayout.LabelField($"Y    {box.minY:0.#####} to {box.maxY:0.#####} m");
                EditorGUILayout.LabelField($"Width  {box.width:0.#####} m     Length  {box.length:0.#####} m");
            }
            else
            {
                EditorGUILayout.LabelField("Waiting for box data.", EditorStyles.miniLabel);
            }
        }
    }

    public override void OnInspectorGUI()
    {
        DrawDefaultInspector();
        var receiver = (PoELiDARReceiver)target;
        DrawGeometry(receiver);
        var blobs = receiver.Blobs;
        EditorGUILayout.Space();
        expanded = EditorGUILayout.Foldout(expanded, $"Blobs ({blobs.Count})", true, EditorStyles.foldoutHeader);
        if (!expanded) return;

        if (blobs.Count == 0)
        {
            string status = !Application.isPlaying ? "Enter Play Mode to view live blobs."
                : !receiver.isActiveAndEnabled ? "Receiver disabled."
                : !receiver.IsListening ? "Waiting for UDP port."
                : !receiver.HasSignal ? "Waiting for UDP data." : "No blobs detected.";
            EditorGUILayout.LabelField(status, EditorStyles.miniLabel);
            return;
        }

        foreach (var blob in blobs)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"ID {blob.id}", EditorStyles.boldLabel);
                EditorGUILayout.LabelField($"X  {blob.x:0.#####} m     Y  {blob.y:0.#####} m");
                EditorGUILayout.LabelField($"Size  {blob.size:0.#####} m     Points  {blob.points}");
            }
        }
    }
}
