using UnityEngine;

public class CameraFollow : MonoBehaviour
{
    [Header("Target & Posisi")]
    public Transform target;
    public Vector3 offset = new Vector3(2f, 0f, -10f);
    public float smoothSpeed = 8f;

    [Header("Batas Gerak Kamera (X)")]
    public float minX = 0f;
    public float maxX = 25f;

    [Header("Ikuti Ketinggian (Opsional)")]
    public bool followY = false;
    public float minY = 0f;
    public float maxY = 5f;

    void LateUpdate()
    {
        if (target == null) return;

        float targetX = Mathf.Clamp(target.position.x + offset.x, minX, maxX);
        float targetY = followY
            ? Mathf.Clamp(target.position.y + offset.y, minY, maxY)
            : transform.position.y;

        Vector3 desiredPosition = new Vector3(targetX, targetY, offset.z);
        transform.position = Vector3.Lerp(transform.position, desiredPosition, smoothSpeed * Time.deltaTime);
    }
}