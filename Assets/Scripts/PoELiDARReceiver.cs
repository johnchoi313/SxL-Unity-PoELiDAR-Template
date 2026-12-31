using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

/// <summary>
/// Receives a complete list of LiDAR contacts in each UDP message.
/// Attach this to the GameObject that defines the origin of the tracking area.
/// Other scripts can read receiver.Blobs in LateUpdate or subscribe to Updated.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("PoELiDAR/PoELiDAR Receiver")]
public sealed class PoELiDARReceiver : MonoBehaviour
{
    #region What comes over the network

    // JsonUtility matches JSON keys to fields with the same spelling and case.
    // Minimal message with one blob. Current senders also include lidars and bounds.
    // {"frame":42,"blobs":[{"id":7,"x":1.2,"y":-0.4,"size":0.18,"points":12}]}

    [Serializable]
    public struct Blob
    {
        // The sender assigns this ID. Use long so large tracking IDs still fit.
        // IDs may be renumbered each frame if Increment blobs is off.
        public long id;

        // Coordinates in meters, relative to the box drawn in the middleware.
        // The sender has already applied the selected origins and axis flips.
        public float x;
        public float y;

        // Estimated diameter in meters and number of contributing scan points.
        public float size;
        public int points;

        // Convenience property for scripts that work in two dimensions.
        public Vector2 Position
        {
            get
            {
                return new Vector2(x, y);
            }
        }
    }

    [Serializable]
    public struct Lidar
    {
        // One-based sensor number in the middleware sidebar.
        public int lidarnum;

        // Position in box meters. A sensor can sit outside the tracked area.
        public float x;
        public float y;

        // Degrees from positive box Y toward positive box X.
        // For a model facing +Z, use receiver.SurfaceRotation * Quaternion.Euler(0, rotation, 0) locally.
        public float rotation;
    }

    [Serializable]
    public struct BoxBounds
    {
        // The lowest and highest coordinates after choosing each axis origin.
        public float minX;
        public float maxX;
        public float minY;
        public float maxY;

        // In meters. Width runs along X. Length runs along Z on floors and Y on walls.
        public float width;
        public float length;
    }

    [Serializable]
    private class Packet
    {
        // Sequence number from the sender. It can restart when UDP is restarted.
        public long frame;

        // The JSON key is "blobs". Unity scripts see this array through Blobs.
        public Blob[] blobs;
        public Lidar[] lidars;
        public BoxBounds bounds;
    }

    #endregion

    #region Settings in the Inspector

    public enum SurfaceMode
    {
        Floor,
        Wall
    }

    [Tooltip("Floor maps box Y to Unity Z. Wall maps box Y to Unity Y. Both use the receiver's local axes.")]
    public SurfaceMode surface = SurfaceMode.Floor;

    [Tooltip("Match the middleware UDP destination port. Re-enable to apply changes.")]
    [SerializeField, Range(1, 65535)]
    private int port = 7000;

    [Tooltip("Release contacts after this many seconds without a valid packet.")]
    [SerializeField, Min(0.01f)]
    private float timeoutSeconds = 0.5f;

    [Tooltip("Show yellow bounds, orange LiDAR headings and cyan blob diameters while receiving UDP.")]
    [SerializeField]
    private bool drawGizmos = true;

    #endregion

    #region What other scripts can read

    // This list starts empty, so a foreach loop is safe even before the first packet.
    // Each update replaces the list. Read receiver.Blobs again for the latest data.
    public IReadOnlyList<Blob> Blobs
    {
        get;
        private set;
    } = Array.Empty<Blob>();

    // These describe the calibrated installation even when there are no blobs.
    public IReadOnlyList<Lidar> Lidars
    {
        get;
        private set;
    } = Array.Empty<Lidar>();

    public BoxBounds Bounds
    {
        get;
        private set;
    }

    // The last accepted middleware frame number. This is independent of Unity's frame rate.
    public long Frame
    {
        get;
        private set;
    }

    // A valid packet with zero blobs still means the sender is communicating.
    public bool HasSignal
    {
        get;
        private set;
    }

    // A port can be open while the receiver is still waiting for its first packet.
    public bool IsListening
    {
        get
        {
            return socket != null;
        }
    }

    // Called on Unity's main thread after the data changes or the signal is lost.
    // A listener can subscribe in OnEnable and unsubscribe in OnDisable.
    public event Action<PoELiDARReceiver> Updated;

    #endregion

    #region Network resources and timing

    private const int MaxPacketsPerFrame = 32;
    private const double RetrySeconds = 5;

    // Reuse one byte array large enough for a full IPv4 UDP message.
    private readonly byte[] buffer = new byte[65536];
    private Socket socket;

    // Both timestamps use real seconds since Unity started.
    private double lastReceived;
    private double nextRetry;

    #endregion

    #region Receiving updates and handling signal loss

    private void OnEnable()
    {
        // Start listening as soon as the component becomes active.
        nextRetry = 0;
        OpenSocket();
    }

    private void Update()
    {
        // Real time keeps our network timers running even when Time.timeScale is zero.
        double now = Time.realtimeSinceStartupAsDouble;

        if (socket == null && now >= nextRetry)
        {
            OpenSocket();
        }

        Packet latest = ReadLatestPacket();

        if (latest != null)
        {
            // Each packet describes the entire surface. Replacing the list also
            // removes any blobs that disappeared since the previous packet.
            Frame = latest.frame;
            Blobs = latest.blobs;
            Bounds = latest.bounds;

            // Older senders only supply blobs. Keep those packets usable too.
            if (latest.lidars == null)
            {
                Lidars = Array.Empty<Lidar>();
            }
            else
            {
                Lidars = latest.lidars;
            }

            lastReceived = now;
            HasSignal = true;

            // Subscribers now see all values from the same update.
            NotifyListeners();
        }
        else if (now - lastReceived >= timeoutSeconds)
        {
            // A quiet network could mean the sender stopped while someone was
            // in a zone. Clear old positions so the zone cannot stay stuck on.
            ClearSignal();
        }
    }

    private void ClearSignal()
    {
        // Notify listeners only once during a period of silence.
        if (!HasSignal)
        {
            return;
        }

        HasSignal = false;
        Blobs = Array.Empty<Blob>();
        Lidars = Array.Empty<Lidar>();
        Bounds = new BoxBounds();
        NotifyListeners();
    }

    private void NotifyListeners()
    {
        // Updated is null when no other script has subscribed.
        if (Updated != null)
        {
            Updated(this);
        }
    }

    #endregion

    #region Reading and validating messages

    private Packet ReadLatestPacket()
    {
        if (socket == null)
        {
            return null;
        }

        Packet latest = null;

        try
        {
            // Several packets can arrive between Unity frames. Keep the last valid
            // one we read and cap the work so a busy sender cannot stall the game.
            for (int i = 0; i < MaxPacketsPerFrame; i++)
            {
                // A zero timeout checks for waiting data without pausing Unity.
                if (!socket.Poll(0, SelectMode.SelectRead))
                {
                    break;
                }

                int byteCount = socket.Receive(buffer);

                if (byteCount == 0)
                {
                    continue;
                }

                Packet packet = DecodePacket(byteCount);

                // A malformed message should never overwrite a good one.
                if (packet != null)
                {
                    latest = packet;
                }
            }
        }
        catch (SocketException error)
        {
            // WouldBlock simply means there was no data left when Receive ran.
            // Only other socket errors require us to reopen the port.
            if (error.SocketErrorCode != SocketError.WouldBlock)
            {
                ScheduleRetry(error);
            }
        }

        return latest;
    }

    private Packet DecodePacket(int byteCount)
    {
        // Only decode the bytes just received. The rest of the buffer may still
        // contain part of a longer message from an earlier frame.
        string json = Encoding.UTF8.GetString(buffer, 0, byteCount);
        Packet packet;

        try
        {
            packet = JsonUtility.FromJson<Packet>(json);
        }
        catch (ArgumentException)
        {
            // Other programs may send unrelated data to this UDP port.
            return null;
        }

        // Missing data is invalid. An empty blobs array is a valid release.
        if (packet == null || packet.frame < 1 || packet.blobs == null)
        {
            return null;
        }

        foreach (Blob blob in packet.blobs)
        {
            // Reject the entire snapshot if any contact has impossible values.
            // Negative coordinates are valid when the box origin is centered.
            if (blob.id < 1 || blob.points < 0 || blob.size < 0)
            {
                return null;
            }

            // NaN and infinity would produce invalid Unity positions or scales.
            if (!float.IsFinite(blob.x) || !float.IsFinite(blob.y) || !float.IsFinite(blob.size))
            {
                return null;
            }
        }

        return packet;
    }

    #endregion

    #region Opening, recovering and closing the UDP socket

    private void OpenSocket()
    {
        try
        {
            // IPv4 UDP delivers one message at a time, without a connection handshake.
            socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

            // Reserve the port for this receiver and listen on all local IPv4
            // interfaces, including localhost and the computer's Ethernet adapter.
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Any, port));

            // Receive must never wait for network traffic on Unity's main thread.
            socket.Blocking = false;
        }
        catch (SocketException error)
        {
            ScheduleRetry(error);
        }
    }

    private void ScheduleRetry(SocketException error)
    {
        // Release any partially opened socket. Update will try again after a
        // delay, giving another application time to release a busy port.
        CloseSocket();
        nextRetry = Time.realtimeSinceStartupAsDouble + RetrySeconds;

        string message = "PoELiDAR UDP " + port + " failed. ";
        message += "Retrying in " + RetrySeconds + " seconds. ";
        message += error.Message;

        Debug.LogWarning(message, this);
    }

    private void CloseSocket()
    {
        if (socket != null)
        {
            socket.Dispose();
            socket = null;
        }
    }

    private void OnDisable()
    {
        // Unity also calls this when leaving Play Mode. Free the port immediately.
        CloseSocket();
        ClearSignal();
    }

    #endregion

    #region Mapping 2D coordinates into Unity

    // Use one matrix for both the public position helpers and the Scene view.
    // Unity applies the right side first. Choose Floor or Wall, then apply
    // the manager's scale, rotation and position, including any parent transforms.
    private Matrix4x4 GetSurfaceToWorldMatrix()
    {
        Matrix4x4 surfaceToManager = Matrix4x4.Rotate(SurfaceRotation);
        return transform.localToWorldMatrix * surfaceToManager;
    }

    // Convert one point from the UDP packet to a world position.
    // With an unchanged manager, (2, 3) becomes (2, 0, 3) on a floor or
    // (2, 3, 0) on a wall. The optional offset is in local units above the surface.
    public Vector3 GetWorldPosition(float x, float y, float offset = 0f)
    {
        Vector3 surfacePoint = new Vector3(x, offset, y);
        return GetSurfaceToWorldMatrix().MultiplyPoint3x4(surfacePoint);
    }

    // These shortcuts let other scripts pass a complete blob or sensor.
    public Vector3 GetWorldPosition(Blob blob)
    {
        return GetWorldPosition(blob.x, blob.y);
    }

    public Vector3 GetWorldPosition(Lidar lidar)
    {
        return GetWorldPosition(lidar.x, lidar.y);
    }

    // Get a snapshot of every blob center. Element i belongs to Blobs[i].
    // An empty frame returns an empty array. The original UDP data stays unchanged.
    public Vector3[] GetTransformedWorldPositions()
    {
        Vector3[] positions = new Vector3[Blobs.Count];
        Matrix4x4 surfaceToWorld = GetSurfaceToWorldMatrix();

        for (int i = 0; i < Blobs.Count; i++)
        {
            Blob blob = Blobs[i];
            Vector3 surfacePoint = new Vector3(blob.x, 0f, blob.y);
            positions[i] = surfaceToWorld.MultiplyPoint3x4(surfacePoint);
        }

        return positions;
    }

    // For a game that reads positions every frame, create a List<Vector3> once
    // and pass it here in LateUpdate. Reuse its storage instead of allocating
    // a fresh array each time. Recalculate even if only the manager has moved.
    public void GetTransformedWorldPositions(List<Vector3> positions)
    {
        positions.Clear();
        Matrix4x4 surfaceToWorld = GetSurfaceToWorldMatrix();

        foreach (Blob blob in Blobs)
        {
            Vector3 surfacePoint = new Vector3(blob.x, 0f, blob.y);
            positions.Add(surfaceToWorld.MultiplyPoint3x4(surfacePoint));
        }
    }


    // Start with the XZ floor. Turning it -90 degrees around X moves
    // forward (+Z) to up (+Y) and the surface normal (+Y) toward -Z.
    public Quaternion SurfaceRotation
    {
        get
        {
            if (surface == SurfaceMode.Wall)
            {
                return Quaternion.Euler(-90f, 0f, 0f);
            }

            return Quaternion.identity;
        }
    }

    #endregion


    #region Optional Scene view preview

    private void OnDrawGizmos()
    {
        if (!drawGizmos || !HasSignal)
        {
            return;
        }

        // Gizmo settings are shared, so restore them after drawing our preview.
        Matrix4x4 previousMatrix = Gizmos.matrix;
        Color previousColor = Gizmos.color;

        // One transform keeps the outline, sensors and blobs aligned when the
        // manager moves. Rotate the whole preview when switching to a wall.
        Gizmos.matrix = GetSurfaceToWorldMatrix();

        DrawBounds();
        DrawLidars();
        DrawBlobs();

        Gizmos.matrix = previousMatrix;
        Gizmos.color = previousColor;
    }

    private void DrawBounds()
    {
        // Older packets may have no box. We can still draw their blobs.
        if (Bounds.maxX <= Bounds.minX || Bounds.maxY <= Bounds.minY)
        {
            return;
        }

        // Use the actual edges so the origin can be at a corner or in the middle.
        // Lift the outline slightly so the floor does not hide it.
        float height = 0.02f;
        Vector3 cornerA = new Vector3(Bounds.minX, height, Bounds.minY);
        Vector3 cornerB = new Vector3(Bounds.maxX, height, Bounds.minY);
        Vector3 cornerC = new Vector3(Bounds.maxX, height, Bounds.maxY);
        Vector3 cornerD = new Vector3(Bounds.minX, height, Bounds.maxY);

        Gizmos.color = Color.yellow;
        Gizmos.DrawLine(cornerA, cornerB);
        Gizmos.DrawLine(cornerB, cornerC);
        Gizmos.DrawLine(cornerC, cornerD);
        Gizmos.DrawLine(cornerD, cornerA);
    }

    private void DrawLidars()
    {
        Gizmos.color = new Color(1f, 0.45f, 0.05f);

        foreach (Lidar lidar in Lidars)
        {
            // Sensors can be mounted outside the box. Keep their full coordinates.
            Vector3 position = new Vector3(lidar.x, 0.06f, lidar.y);
            Gizmos.DrawSphere(position, 0.06f);

            // The middleware already applies axis flips. At 0 degrees the arrow
            // points along box +Y (forward on floors, up on walls). At 90 degrees it points right.
            Quaternion heading = Quaternion.Euler(0f, lidar.rotation, 0f);
            Vector3 forward = heading * Vector3.forward;
            Vector3 right = heading * Vector3.right;

            // Draw a 40 cm shaft and two short lines back from its tip.
            Vector3 tip = position + forward * 0.4f;
            Vector3 arrowBase = tip - forward * 0.1f;

            Gizmos.DrawLine(position, tip);
            Gizmos.DrawLine(tip, arrowBase - right * 0.06f);
            Gizmos.DrawLine(tip, arrowBase + right * 0.06f);

#if UNITY_EDITOR
            // Scene view labels use world coordinates. Convert the label anchor
            // explicitly because Handles does not use the Gizmos drawing matrix.
            Vector3 labelPosition = GetWorldPosition(lidar.x + 0.1f, lidar.y, position.y);
            UnityEditor.Handles.Label(labelPosition, "LiDAR " + lidar.lidarnum);
#endif
        }
    }

    private void DrawBlobs()
    {
        Gizmos.color = Color.cyan;

        foreach (Blob blob in Blobs)
        {
            // The preview shows the measured radius. BlobZoneSample controls
            // the separate, fixed-size spheres that appear in the Game view.
            Vector3 center = new Vector3(blob.x, 0f, blob.y);
            float radius = blob.size / 2f;

            Gizmos.DrawWireSphere(center, radius);
        }
    }

    #endregion
}
