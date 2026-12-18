using UnityEngine;

// Scripted walk, e.g. through a door into the next room. The rig turns towards each waypoint,
// walks there (speeding up and slowing down gently, so the first-person view never jerks) and finally turns to the
// last waypoint's facing.
public class WalkPath : MonoBehaviour
{
    [SerializeField] Transform[] waypoints;
    [SerializeField] float walkSpeed = 1.3f;
    [Tooltip("Seconds to reach walkSpeed from standing, and to stop again.")]
    [SerializeField] float accelSeconds = 0.35f;
    [Tooltip("Average degrees per second; each turn also gets turnEaseSeconds extra to ease in and out.")]
    [SerializeField] float turnSpeed = 180f;
    [SerializeField] float turnEaseSeconds = 0.2f;
    [Tooltip("Distance between two step sounds in metres.")]
    [SerializeField] float stepLength = 0.65f;

    float sinceStep;

    public Awaitable Walk(Transform rig) => WalkTo(rig, true, waypoints);

    public Transform First => waypoints[0];

    // Walks along points; turnAtEnd false keeps facing the way the rig walked.
    public async Awaitable WalkTo(Transform rig, bool turnAtEnd, params Transform[] points)
    {
        float accel = walkSpeed / accelSeconds, speed = 0f;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 target = new Vector3(points[i].position.x, rig.position.y, points[i].position.z);
            Vector3 dir = target - rig.position;
            if (dir.sqrMagnitude > 0.0001f && Quaternion.Angle(rig.rotation, Quaternion.LookRotation(dir)) > 0.1f)
            {
                await TurnTo(rig, Quaternion.LookRotation(dir));
                speed = 0f;
            }

            // Only stop on the point if the walk ends or turns there; straight on (e.g. through a doorway) keeps the pace.
            Vector3 next = i + 1 < points.Length ? points[i + 1].position - points[i].position : Vector3.zero;
            next.y = 0f;
            bool stop = next.sqrMagnitude < 0.0001f || Vector3.Angle(dir, next) > 0.1f;
            while (rig.position != target)
            {
                // Speed up, then brake just enough to stop on the point (the small minimum makes sure it arrives).
                float left = Vector3.Distance(rig.position, target);
                float brake = stop ? Mathf.Sqrt(2f * accel * left) : walkSpeed;
                speed = Mathf.Max(Mathf.Min(speed + accel * Time.deltaTime, walkSpeed, brake), 0.1f);
                rig.position = Vector3.MoveTowards(rig.position, target, speed * Time.deltaTime);
                sinceStep += speed * Time.deltaTime;
                if (sinceStep >= stepLength)
                {
                    sinceStep = 0;
                    UiSfx.Play(UiSfx.Step);
                }
                await Awaitable.NextFrameAsync();
            }
        }
        if (turnAtEnd)
            await TurnTo(rig, Quaternion.Euler(0f, points[points.Length - 1].eulerAngles.y, 0f));
    }

    async Awaitable TurnTo(Transform rig, Quaternion target)
    {
        Quaternion from = rig.rotation;
        float angle = Quaternion.Angle(from, target);
        if (angle > 0.1f)
        {
            float seconds = angle / turnSpeed + turnEaseSeconds;
            for (float t = 0f; t < seconds; t += Time.deltaTime)
            {
                rig.rotation = Quaternion.Slerp(from, target, Mathf.SmoothStep(0f, 1f, t / seconds));
                await Awaitable.NextFrameAsync();
            }
        }
        rig.rotation = target;
    }
}
