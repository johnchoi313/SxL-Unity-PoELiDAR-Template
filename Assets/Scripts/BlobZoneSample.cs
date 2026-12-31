using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Shows one transparent sphere for each LiDAR blob.
/// A colored zone lights up while at least one blob center is inside it.
/// Start reading at LateUpdate to see what happens each frame.
/// </summary>
public sealed class BlobZoneSample : MonoBehaviour
{
    #region Settings in the Inspector

    [Tooltip("Drag the PoELiDAR Manager here. It receives the blob positions.")]
    public PoELiDARReceiver receiver;

    [Tooltip("An inactive sphere with a transparent material. We make copies as needed.")]
    public Transform sphereTemplate;

    [Tooltip("All spheres use this diameter in meters, regardless of measured blob size.")]
    [Min(0.01f)]
    public float sphereDiameter = 0.3f;

    // Opacity runs from 0 (invisible) to 1 (fully visible).
    [Range(0f, 1f)]
    public float emptyOpacity = 0.15f;

    [Range(0f, 1f)]
    public float inZoneOpacity = 0.85f;

    // Each entry represents one colored cylinder. See the Zone class below.
    public Zone[] zones = Array.Empty<Zone>();

    // Keep the spheres we create so we can reuse them as people come and go.
    // The inactive template itself is separate from this list.
    private readonly List<Transform> markers = new List<Transform>();

    #endregion

    #region What happens each frame

    private void LateUpdate()
    {
        // Unity calls LateUpdate after all Update methods have finished.
        // This gives the receiver time to process new packets before we read Blobs.

        // 1. Count from zero each frame. A person who walked away will no longer
        //    be in the list, so their old zone will automatically become empty.
        ResetZoneCounts();

        // 2. Use the latest positions to count blobs in each zone and place spheres.
        //    If the receiver is missing or disabled, leave all counts at zero.
        int spheresInUse = 0;

        if (receiver != null && receiver.isActiveAndEnabled)
        {
            foreach (PoELiDARReceiver.Blob blob in receiver.Blobs)
            {
                Vector3 surfacePosition = receiver.GetWorldPosition(blob);

                CountBlobInZones(surfacePosition);

                // Zone detection also works if we leave the sphere template unassigned.
                if (sphereTemplate != null)
                {
                    ShowSphere(spheresInUse, surfacePosition);
                    spheresInUse++;
                }
            }
        }

        // 3. Hide any extra spheres from the previous frame.
        HideUnusedSpheres(spheresInUse);

        // 4. After counting every blob, set each zone's opacity once.
        UpdateZoneColors();
    }

    #endregion

    #region Counting blobs

    private void ResetZoneCounts()
    {
        foreach (Zone zone in zones)
        {
            zone.numBlobs = 0;
        }
    }

    private void CountBlobInZones(Vector3 surfacePosition)
    {
        // Check every zone. A blob in an overlap can activate both zones.
        foreach (Zone zone in zones)
        {
            if (zone.Contains(surfacePosition))
            {
                zone.numBlobs++;
            }
        }
    }

    private void UpdateZoneColors()
    {
        foreach (Zone zone in zones)
        {
            zone.Show(emptyOpacity, inZoneOpacity);
        }
    }

    #endregion

    #region Creating and reusing spheres

    private void ShowSphere(int index, Vector3 surfacePosition)
    {
        // The first blob uses sphere 0, the second uses sphere 1, and so on.
        // These numbers are temporary slots. A blob's tracking ID can be much larger.
        if (index == markers.Count)
        {
            // Instantiate copies the template and parents the copy under Zones.
            Transform newSphere = Instantiate(sphereTemplate, transform);
            markers.Add(newSphere);
        }

        Transform sphere = markers[index];

        // A standard Unity sphere is one unit across. Use the same scale on
        // all three axes to keep it round. Keep the Zones parent at scale (1, 1, 1).
        sphere.localScale = Vector3.one * sphereDiameter;

        // Move the center one radius away from the floor or wall.
        // A 30 cm sphere needs its center 15 cm above the tracked point.
        float radius = sphereDiameter / 2f;
        Vector3 heightOffset = receiver.transform.rotation * receiver.SurfaceRotation * Vector3.up * radius;
        sphere.position = surfacePosition + heightOffset;

        // The template starts inactive. Show its copy once it is in position.
        if (!sphere.gameObject.activeSelf)
        {
            sphere.gameObject.SetActive(true);
        }
    }

    private void HideUnusedSpheres(int spheresInUse)
    {
        // If we had five spheres and now need two, keep slots 0 and 1 visible.
        // Hide slots 2, 3 and 4 until we need them again.
        for (int i = spheresInUse; i < markers.Count; i++)
        {
            Transform sphere = markers[i];

            if (sphere != null && sphere.gameObject.activeSelf)
            {
                sphere.gameObject.SetActive(false);
            }
        }
    }

    #endregion

    #region Cleanup

    private void OnDisable()
    {
        // LateUpdate stops running when disabled. Reset the display immediately.
        HideUnusedSpheres(0);
        ResetZoneCounts();
        UpdateZoneColors();
    }

    private void OnDestroy()
    {
        // Remove only the copies we created. Leave the original template alone.
        foreach (Transform sphere in markers)
        {
            if (sphere != null)
            {
                Destroy(sphere.gameObject);
            }
        }
    }

    #endregion

    #region How one colored zone works

    // Serializable lets Unity display these fields inside the Zones list.
    [Serializable]
    public class Zone
    {
        [Tooltip("The vertical cylinder's Capsule Collider defines the circular area.")]
        public CapsuleCollider trigger;

        // Watch these values in the Inspector during Play Mode.
        public int numBlobs;
        public bool active;

        // Reuse the renderer and its color settings across frames.
        private Renderer visual;
        private MaterialPropertyBlock properties;

        public bool Contains(Vector3 point)
        {
            // A missing or disabled collider cannot detect blobs.
            if (trigger == null || !trigger.enabled || !trigger.gameObject.activeInHierarchy)
            {
                return false;
            }

            // Convert the world position into the cylinder's own coordinate system.
            // This keeps the test aligned when someone moves or resizes the zone.
            Vector3 localPoint = trigger.transform.InverseTransformPoint(point);
            Vector3 offset = localPoint - trigger.center;

            // Look straight down at the cylinder. Its footprint is a circle.
            // Ignore height and measure the distance from the center on X and Z.
            // Comparing squared distances avoids calculating a square root.
            float distanceSquared = offset.x * offset.x + offset.z * offset.z;
            float radiusSquared = trigger.radius * trigger.radius;

            // A blob exactly on the edge counts as inside.
            return distanceSquared <= radiusSquared;
        }

        public void Show(float idle, float occupied)
        {
            // If two blobs enter and one leaves, the remaining blob keeps it lit.
            active = numBlobs > 0;

            if (trigger == null)
            {
                return;
            }

            // The renderer and collider live on the same cylinder. Find the
            // renderer once, then look it up again only if the trigger changes.
            if (visual == null || visual.transform != trigger.transform)
            {
                visual = trigger.GetComponent<Renderer>();
            }

            if (visual == null || visual.sharedMaterial == null)
            {
                return;
            }

            // A property block changes just this cylinder's appearance without
            // editing the material asset or other objects that share it.
            if (properties == null)
            {
                properties = new MaterialPropertyBlock();
            }

            // Keep the original red, green or blue. Only change alpha (opacity).
            Color color = visual.sharedMaterial.color;

            if (active)
            {
                color.a = occupied;
            }
            else
            {
                color.a = idle;
            }

            // The sample uses Unity's Standard shader in Fade mode.
            // Its main color property is named "_Color".
            properties.SetColor("_Color", color);
            visual.SetPropertyBlock(properties);
        }
    }

    #endregion
}
