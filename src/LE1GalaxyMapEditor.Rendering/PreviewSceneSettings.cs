using SharpDX;

namespace LE1GalaxyMapEditor.Rendering;

/// <summary>BIOA_NOR10_03_GM_LAY's CameraPlanet stage in metres with Y up.</summary>
internal readonly record struct PreviewSceneSettings(
    Matrix Planet, Matrix Corona, Matrix ViewProjection, Vector3 Camera)
{
    private const float PlanetScale = 5.542915f;
    private const float CoronaScale = 5.542912f * 0.99f;
    private const float UnrealRotator = 360f / 65536f;
    private static readonly Vector3 Origin = new(-5406.77295f, 13571.8086f, -40187.1992f);
    private static readonly Vector3 GameCamera = Position(-5040.5386f, 13284.039f, -39833.92f);
    private static readonly Vector3 ToCamera = Vector3.Normalize(GameCamera);
    private static readonly Matrix GamePlanet = Matrix.Scaling(5.542913f, PlanetScale, PlanetScale) *
        Rotation(45, 18046 * UnrealRotator, -31162 * UnrealRotator);
    private static readonly Matrix GameCorona = Matrix.Scaling(CoronaScale) *
        Rotation(-5024 * UnrealRotator, -1469 * UnrealRotator, -3365 * UnrealRotator);
    private static readonly Matrix GameView = CreateGameView();
    // StaticMeshActor_6, tagged PlanetSphere. The sky stays on its own
    // original camera when inspecting the globe outside the stage.
    public static readonly Matrix Sky = Matrix.Scaling(3) *
        Rotation(4092 * UnrealRotator, -32808 * UnrealRotator, -40 * UnrealRotator) *
        Matrix.Translation(Position(-5246.124f, 13339.051f, -39696.047f));
    public static readonly Matrix SkyViewProjection = GameView *
        Matrix.PerspectiveFovRH(2 * MathF.Atan(9f / 16), 16f / 9, 0.01f, 100f);

    public static Vector3 SkyCamera => GameCamera;

    public static readonly Vector4 Light1 = new(Position(-4855.09912f, 13333.7559f, -39852.4414f), 10f);
    public static readonly Vector4 Light2 = new(Position(-5756.09912f, 12637.3496f, -39954.3008f), 10f);

    public static PreviewSceneSettings Create(PlanetPreviewOptions options, int width, int height, bool thumbnail)
    {
        var aspect = width / (float)height;
        var camera = GameCamera;
        var planet = GamePlanet;
        var corona = GameCorona;
        var view = GameView;
        // UE3 specifies a horizontal 90° field of view.
        var fov = 2 * MathF.Atan(1 / aspect);
        if (options.Globe)
        {
            // Dolly straight back so the globe retains the same light directions.
            // The recovered corona is a flat ring. Face it towards this camera and account
            // for the projected sphere silhouette lying in front of the equatorial plane.
            const float radius = PlanetScale * SphereMesh.Radius;
            const float distance = 25f;
            var tangentDistance = MathF.Sqrt(distance * distance - radius * radius);
            var fit = thumbnail ? 1 - 1f / Math.Max(2, Math.Min(width, height)) : 0.82f;
            fov = 2 * MathF.Atan(radius / (fit * Math.Min(aspect, 1) * tangentDistance));
            camera = ToCamera * distance;
            view = Matrix.LookAtRH(camera, Vector3.Zero, Vector3.UnitY);
            var billboard = Matrix.Transpose(view);
            billboard.M14 = billboard.M24 = billboard.M34 = 0;
            // V=0 and V=1 meet at the mesh's local Y poles. Orient the globe
            // equator-on to keep those UV pinches out of the default inspection view.
            planet = Matrix.Scaling(PlanetScale) * Matrix.RotationZ(-0.36f) * billboard;
            corona = Matrix.Scaling(CoronaScale * distance / tangentDistance)
                * Matrix.RotationY(-MathUtil.PiOverTwo) * billboard;
        }

        if (options.Globe && (options.Yaw != 0 || options.Pitch != 0))
        {
            // Orbit the material under stationary lights; dragging never alters the camera
            // or authored parameters. Only the sphere rotates, never the corona billboard.
            var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, ToCamera));
            var up = Vector3.Cross(ToCamera, right);
            planet *= Matrix.RotationAxis(up, MathUtil.DegreesToRadians(options.Yaw))
                * Matrix.RotationAxis(right, MathUtil.DegreesToRadians(options.Pitch));
        }

        var projection = Matrix.PerspectiveFovRH(fov, aspect, 0.01f, 100f);
        var zoom = Math.Clamp(options.Zoom, 1, 5);
        if (zoom > 1)
        {
            // Crop via the projection before rasterisation, so close inspection picks higher
            // mip levels. The game-frame centre is mostly sky; focus below the horizon.
            projection.M11 *= zoom;
            projection.M22 *= zoom;
            if (!options.Globe)
            {
                projection.M31 = -0.28f * (zoom - 1);
                projection.M32 = -0.4f * (zoom - 1);
            }
        }
        return new PreviewSceneSettings(planet, corona, view * projection, camera);
    }

    private static Matrix CreateGameView()
    {
        var rotation = Rotation(5025 * UnrealRotator, -35019 * UnrealRotator, -2 * UnrealRotator);
        var forward = Vector3.Normalize(new Vector3(rotation.M11, rotation.M12, rotation.M13));
        var up = Vector3.Normalize(new Vector3(rotation.M21, rotation.M22, rotation.M23));
        return Matrix.LookAtRH(GameCamera, GameCamera + forward, up);
    }

    private static Vector3 Position(float x, float y, float z) =>
        new((x - Origin.X) / 100f, (z - Origin.Z) / 100f, (y - Origin.Y) / 100f);

    // UE Rotator order with Y and Z exchanged on both axes of the basis.
    private static Matrix Rotation(float pitchDegrees, float yawDegrees, float rollDegrees)
    {
        var (sp, cp) = MathF.SinCos(MathUtil.DegreesToRadians(pitchDegrees));
        var (sy, cy) = MathF.SinCos(MathUtil.DegreesToRadians(yawDegrees));
        var (sr, cr) = MathF.SinCos(MathUtil.DegreesToRadians(rollDegrees));
        return new Matrix(
            cp * cy, sp, cp * sy, 0,
            -(cr * sp * cy + sr * sy), cr * cp, cy * sr - cr * sp * sy, 0,
            sr * sp * cy - cr * sy, -sr * cp, sr * sp * sy + cr * cy, 0,
            0, 0, 0, 1);
    }
}
