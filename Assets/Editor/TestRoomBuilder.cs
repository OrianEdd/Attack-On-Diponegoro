#if UNITY_EDITOR
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace PGIM.Sekiro2D.Editor
{
    /// <summary>
    /// Membangun satu "ruangan uji" prosedural di scene aktif.
    ///
    /// Menu: Tools/Build Test Room
    ///
    /// Aturan main:
    /// - Semua hasil dibuat di bawah satu root GameObject "TestRoom" (kecuali langit,
    ///   yang harus jadi child Main Camera).
    /// - Menjalankan ulang = hapus "TestRoom" lama lalu bangun ulang (idempotent).
    /// - Semua perubahan didaftarkan ke Undo.
    /// - Objek Player, Enemy, dan "Ground" lama tidak dihapus / tidak dipindahkan.
    ///   Hanya renderer "Ground" lama yang dimatikan (collider tetap dipakai sebagai acuan).
    /// - Grid/Tilemap lama hasil lukisan manual di scene TIDAK disentuh sama sekali.
    ///
    /// Skala dunia:
    /// - Skala px -> unit diambil dari tileset itu sendiri, sehingga 1 tile selalu terisi
    ///   penuh oleh sprite-nya. Kalau PPU tileset = 32, maka 1 tile = 1 unit.
    /// - Semua props diseragamkan ke skala yang sama, dan faktor koreksinya dicatat di log.
    /// - Posisi prop dihitung dari sprite.bounds (bukan pivot), sehingga dasar sprite
    ///   selalu menempel permukaan lantai.
    /// </summary>
    public static class TestRoomBuilder
    {
        // ============================ KONSTANTA (bisa disetel) ============================

        // -- Lokasi aset --
        private const string ASSET_ROOT = "Assets/Art/world_assets/";
        private const string TILE_NAME_PREFIX = "tileset_fortress_32_";
        private const string PROP_PATH_BARREL = ASSET_ROOT + "props/barrel.png";
        private const string PROP_PATH_CRATE = ASSET_ROOT + "props/crate.png";
        private const string PROP_PATH_CANNON = ASSET_ROOT + "props/cannon.png";
        private const string PROP_PATH_TORCH = ASSET_ROOT + "props/torch.png";
        private const string PROP_PATH_BANNER = ASSET_ROOT + "props/banner.png";
        private const string PROP_PATH_BATTLEMENT = ASSET_ROOT + "structures/battlement_strip.png";
        private const string SKY_PATH = ASSET_ROOT + "backgrounds/sky_dusk_480x270.png";

        // -- Ukuran ruangan (dalam tile) --
        private const int ROOM_WIDTH_TILES = 40;      // lebar ruangan
        private const int ROOM_HEIGHT_TILES = 14;     // tinggi total ruangan (lantai + dinding + langit)
        private const int FLOOR_HEIGHT_TILES = 3;     // tinggi lantai (baris atas = permukaan jalan)
        private const int WALL_HEIGHT_TILES = 8;      // tinggi dinding di atas lantai
        private const float ROOM_ORIGIN_X_OFFSET = 0f; // geser ruangan dari titik acuan (unit dunia)

        // -- Pijakan tinggi --
        private const float PLATFORM_HEIGHT_TILES = 2.0f; // tinggi permukaan pijakan di atas lantai
        private const int PLATFORM_WIDTH_TILES = 5;       // lebar pijakan (floor_left | floor_mid x3 | floor_right)
        private const int PLATFORM_START_COL = 6;         // kolom mulai pijakan

        // -- Skala dunia --
        private const float FALLBACK_PPU = 32f;        // dipakai kalau tileset tidak bisa diukur
        private const float SKY_COVER_MARGIN = 1.02f;  // kelonggaran liput langit di layar

        // -- Sorting order (semua di sorting layer Default, semua di belakang karakter) --
        private const int SORT_SKY = -100;
        private const int SORT_WALL = -10;
        private const int SORT_BATTLEMENT = -9;
        private const int SORT_WALL_PROP = -4;
        private const int SORT_FLOOR_PROP = -3;
        private const int SORT_FLOOR = -1;

        // -- Layer --
        private const string GROUND_LAYER_NAME = "Ground";
        private const int GROUND_LAYER_FALLBACK = 3;

        // -- Nama objek --
        private const string ROOT_NAME = "TestRoom";
        private const string GRID_NAME = "Grid";
        private const string FLOOR_NAME = "Floor";
        private const string WALL_NAME = "BackWall";
        private const string PLATFORM_NAME = "Platform";
        private const string PLATFORM_GRID_NAME = "PlatformGrid";
        private const string PROPS_NAME = "Props";
        private const string SKY_NAME = "TestRoom_Sky";

        // -- Sheet tileset (6 kolom x 2 baris, sel 32x32) --
        private const int SHEET_COLS = 6;
        private const int SHEET_ROWS = 2;
        private const int SHEET_CELL = 32;

        // -- Indeks tile (urutan row-major dari kiri atas) --
        private const int T_STONE_A = 0;
        private const int T_STONE_B = 1;
        private const int T_STONE_WINDOW = 2;
        private const int T_BRICK_A = 3;
        private const int T_BRICK_B = 4;
        private const int T_FLOOR_MID = 7;
        private const int T_FLOOR_LEFT = 8;
        private const int T_FLOOR_RIGHT = 9;
        private const int T_STONE_DARK = 10;

        // -- Placement props (dalam tile, relatif ke tepi kiri ruangan) --
        private const float BARREL_X = 4.0f;
        private const float CRATE_X = 5.7f;
        private const float CANNON_X = 30.0f;
        private const float TORCH_LEFT_X = 12.0f;
        private const float TORCH_RIGHT_X = 26.0f;
        private const float TORCH_MOUNT_Y = 3.2f;   // tinggi dudukan obor di dinding (dalam tile)
        private const float BANNER_X = 20.0f;
        private const float BANNER_TOP_Y = 7.4f;    // tinggi gantungan spanduk di dinding (dalam tile)
        private const int BATTLEMENT_COUNT = 6;      // jumlah potongan battlement di puncak dinding

        // -- Fallback bila objek "Ground" tidak ditemukan --
        private const float DEFAULT_FLOOR_SURFACE_Y = 0f;

        private const string UNDO_NAME = "Build Test Room";

        // Nama tile untuk laporan.
        private static readonly string[] TILE_NAMES =
        {
            "stone_a", "stone_b", "stone_window", "brick_a", "brick_b", "plaster_damaged",
            "moss", "floor_mid", "floor_left", "floor_right", "stone_dark", "(kosong)"
        };

        // Celah panah (stone_window) - tersebar, jangan rapat.
        private static readonly Vector2Int[] WINDOW_CELLS =
        {
            new Vector2Int(7, 5),
            new Vector2Int(18, 7),
            new Vector2Int(28, 4)
        };

        // Bagian bata di sisi kanan dinding.
        private const int BRICK_SECTION_COLUMNS = 5;

        // =====================================================================================

        [MenuItem("Tools/Build Test Room")]
        public static void BuildTestRoom()
        {
            var report = new StringBuilder();
            report.AppendLine("[TestRoom] ===== Build Test Room =====");

            Scene scene = SceneManager.GetActiveScene();
            report.AppendLine("[TestRoom] Scene aktif: " + scene.name);

            // -- 1. Bersihkan hasil build sebelumnya (idempotent) --
            report.Append(CleanupPreviousBuild(scene));

            // -- 2. Muat + verifikasi tile, sekaligus mengukur skala dunia (px -> unit) --
            Dictionary<int, Tile> tiles;
            float worldPpu;
            report.Append(LoadAndVerifyTiles(out tiles, out worldPpu));

            // 1 tile = 32 px pada tileset, jadi ukuran 1 tile dalam unit dunia:
            float cellUnits = SHEET_CELL / worldPpu;

            // -- 3. Baca acuan dari scene: top-Y collider Ground lama --
            float floorSurfaceY;
            report.Append(ReadGroundReference(scene, out floorSurfaceY));

            // -- 4. Titik acuan X: Player, kalau tidak ada pakai Ground, kalau tidak ada 0 --
            float anchorX;
            report.Append(ReadHorizontalAnchor(scene, out anchorX));

            // -- 5. Root + Grid utama --
            GameObject root = new GameObject(ROOT_NAME);
            Undo.RegisterCreatedObjectUndo(root, UNDO_NAME);

            float roomWidth = ROOM_WIDTH_TILES * cellUnits;
            float roomLeft = anchorX - roomWidth * 0.5f + ROOM_ORIGIN_X_OFFSET;
            Vector3 gridOrigin = new Vector3(roomLeft, floorSurfaceY - FLOOR_HEIGHT_TILES * cellUnits, 0f);

            GameObject gridGo = new GameObject(GRID_NAME);
            Undo.RegisterCreatedObjectUndo(gridGo, UNDO_NAME);
            ParentTo(gridGo, root.transform);
            Grid grid = EnsureComponent<Grid>(gridGo);
            grid.cellSize = new Vector3(cellUnits, cellUnits, 0f);
            grid.cellSwizzle = GridLayout.CellSwizzle.XYZ;
            grid.cellLayout = GridLayout.CellLayout.Rectangle;
            gridGo.transform.position = gridOrigin;

            report.AppendLine(string.Format(
                "[TestRoom] Skala dunia: PPU tileset {0:0.###} -> 1 tile = {1:0.###} unit. " +
                "Grid: cellSize {2}, origin {3} (permukaan lantai Y = {4:0.###}, tepi kiri X = {5:0.###}).",
                worldPpu, cellUnits, grid.cellSize, gridOrigin, floorSurfaceY, roomLeft));

            if (FLOOR_HEIGHT_TILES + WALL_HEIGHT_TILES > ROOM_HEIGHT_TILES)
            {
                report.AppendLine(string.Format(
                    "[TestRoom] PERINGATAN: lantai {0} + dinding {1} melebihi tinggi ruangan {2}.",
                    FLOOR_HEIGHT_TILES, WALL_HEIGHT_TILES, ROOM_HEIGHT_TILES));
            }

            // -- 6. Lantai, dinding, pijakan --
            BuildFloor(gridGo, tiles);
            BuildWall(gridGo, tiles);
            report.Append(BuildPlatform(root, roomLeft, floorSurfaceY, cellUnits, tiles));

            // -- 7. Props --
            GameObject propsRoot = new GameObject(PROPS_NAME);
            Undo.RegisterCreatedObjectUndo(propsRoot, UNDO_NAME);
            ParentTo(propsRoot, root.transform);

            report.Append(BuildProps(propsRoot, roomLeft, floorSurfaceY, cellUnits, worldPpu));

            // -- 8. Langit (child Main Camera) --
            report.Append(BuildSky());

            // -- 9. Renderer "Ground" lama dimatikan (collider & posisi tetap) --
            report.Append(DisableOldGroundRenderer(scene));

            // -- 10. Diagnostik skala Player --
            report.Append(ReportPlayerScale(scene));

            EditorSceneManager.MarkSceneDirty(scene);

            report.AppendLine("[TestRoom] ===== Selesai =====");
            Debug.Log(report.ToString());
        }

        // ================================ BAGIAN-BAGIAN ================================

        /// <summary>
        /// Hapus hasil build sebelumnya: root "TestRoom" dan langit di bawah kamera.
        /// Grid/Tilemap lama milik scene tidak disentuh.
        /// </summary>
        private static string CleanupPreviousBuild(Scene scene)
        {
            var sb = new StringBuilder();

            GameObject oldRoot = FindByName(scene, ROOT_NAME);
            if (oldRoot != null)
            {
                Undo.DestroyObjectImmediate(oldRoot);
                sb.AppendLine("[TestRoom] Root lama \"" + ROOT_NAME + "\" dihapus.");
            }

            Camera cam = FindMainCamera(scene);
            if (cam != null)
            {
                Transform oldSky = FindChildByName(cam.transform, SKY_NAME);
                if (oldSky != null)
                {
                    Undo.DestroyObjectImmediate(oldSky.gameObject);
                    sb.AppendLine("[TestRoom] Langit lama dihapus.");
                }
            }

            // Grid lama milik scene dibiarkan apa adanya (bukan bagian dari build ini).
            GameObject legacyGrid = FindLegacyGrid(scene);
            if (legacyGrid != null)
            {
                sb.AppendLine("[TestRoom] Grid lama \"" + legacyGrid.name + "\" di scene tidak disentuh.");
            }

            if (sb.Length == 0) sb.AppendLine("[TestRoom] Tidak ada build sebelumnya.");
            return sb.ToString();
        }

        /// <summary>
        /// Cari asset Tile lewat AssetDatabase, lalu verifikasi bahwa sprite rect tiap tile
        /// benar-benar sesuai urutan row-major (kolom/baris) pada sheet 6x2.
        /// Sekaligus mengukur PPU efektif tileset = skala px -> unit dunia.
        /// </summary>
        private static string LoadAndVerifyTiles(out Dictionary<int, Tile> tiles, out float worldPpu)
        {
            var sb = new StringBuilder();
            tiles = new Dictionary<int, Tile>();

            string[] guids = AssetDatabase.FindAssets("t:Tile " + TILE_NAME_PREFIX);
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                Tile tile = AssetDatabase.LoadAssetAtPath<Tile>(path);
                if (tile == null) continue;

                string fileName = System.IO.Path.GetFileNameWithoutExtension(path);
                if (!fileName.StartsWith(TILE_NAME_PREFIX)) continue;

                int index;
                if (!int.TryParse(fileName.Substring(TILE_NAME_PREFIX.Length), out index)) continue;

                tiles[index] = tile;
            }

            sb.AppendLine("[TestRoom] Tile ditemukan: " + tiles.Count + " dari " +
                          (SHEET_COLS * SHEET_ROWS) + " sel sheet.");

            int mismatch = 0;
            float measuredPpu = 0f;
            int measuredCount = 0;

            for (int index = 0; index < SHEET_COLS * SHEET_ROWS; index++)
            {
                Tile tile;
                if (!tiles.TryGetValue(index, out tile))
                {
                    sb.AppendLine(string.Format(
                        "[TestRoom]   tile {0,2} ({1}) TIDAK ADA.", index, TILE_NAMES[index]));
                    mismatch++;
                    continue;
                }

                Sprite sprite = tile.sprite;
                if (sprite == null)
                {
                    sb.AppendLine(string.Format(
                        "[TestRoom]   tile {0,2} ({1}) tanpa sprite.", index, TILE_NAMES[index]));
                    mismatch++;
                    continue;
                }

                // Posisi yang diharapkan di sheet: kolom = index % 6, baris = index / 6.
                // Unity menyimpan rect dari bawah, jadi baris atas bernilai y = (rows-1-row)*32.
                int col = index % SHEET_COLS;
                int rowTop = index / SHEET_COLS;
                Rect expected = new Rect(col * SHEET_CELL, (SHEET_ROWS - 1 - rowTop) * SHEET_CELL,
                                         SHEET_CELL, SHEET_CELL);

                bool rectOk = sprite.rect == expected;
                bool sizeOk = sprite.rect.width == SHEET_CELL && sprite.rect.height == SHEET_CELL;
                bool texOk = sprite.texture != null &&
                             sprite.texture.name.Contains(TILE_NAME_PREFIX.TrimEnd('_'));

                float ppu = MeasurePpu(sprite);
                if (ppu > 0f)
                {
                    measuredPpu += ppu;
                    measuredCount++;
                }

                sb.AppendLine(string.Format(
                    "[TestRoom]   tile {0,2} ({1,-16}) kolom {2} baris {3} | rect {4} | ukuran {5}x{6} | PPU {7:0.###}{8}{9}",
                    index, TILE_NAMES[index], col, rowTop, sprite.rect,
                    sprite.rect.width, sprite.rect.height, ppu,
                    rectOk ? "" : " | MISMATCH rect (hope " + expected + ")",
                    sizeOk ? "" : " | MISMATCH ukuran (bukan 32x32)"));

                if (!rectOk || !sizeOk || !texOk) mismatch++;
            }

            sb.AppendLine(mismatch == 0
                ? "[TestRoom] Verifikasi pemetaan tile: SEMUA COCOK (kolom/baris sesuai urutan sheet)."
                : "[TestRoom] Verifikasi pemetaan tile: " + mismatch + " ketidakcocokan (lihat daftar di atas).");

            // PPU tileset = skala px -> unit untuk seluruh dunia.
            if (measuredCount > 0)
            {
                worldPpu = measuredPpu / measuredCount;
                if (measuredCount < SHEET_COLS * SHEET_ROWS)
                {
                    sb.AppendLine(string.Format(
                        "[TestRoom] PERINGATAN: hanya {0} tile yang bisa diukur PPU.", measuredCount));
                }
            }
            else
            {
                worldPpu = FALLBACK_PPU;
                sb.AppendLine(string.Format(
                    "[TestRoom] PERINGATAN: PPU tileset tidak terukur -> memakai fallback {0}.", FALLBACK_PPU));
            }

            return sb.ToString();
        }

        /// <summary>
        /// Baca top-Y collider objek "Ground" lama. Nilai ini dipakai sebagai
        /// permukaan lantai agar karakter tidak melayang / tidak terpendam.
        /// </summary>
        private static string ReadGroundReference(Scene scene, out float floorSurfaceY)
        {
            var sb = new StringBuilder();

            GameObject ground = FindByName(scene, "Ground");
            if (ground == null)
            {
                floorSurfaceY = DEFAULT_FLOOR_SURFACE_Y;
                sb.AppendLine(string.Format(
                    "[TestRoom] Objek \"Ground\" tidak ditemukan -> memakai fallback Y = {0}.", floorSurfaceY));
                return sb.ToString();
            }

            Collider2D col2D = null;
            foreach (Collider2D c in ground.GetComponentsInChildren<Collider2D>())
            {
                if (col2D == null || c.bounds.max.y > col2D.bounds.max.y) col2D = c;
            }

            if (col2D != null)
            {
                floorSurfaceY = col2D.bounds.max.y;
                sb.AppendLine(string.Format(
                    "[TestRoom] Top-Y collider Ground lama ({0}, {1}) = {2:0.###} -> dipakai sebagai permukaan lantai.",
                    ground.name, col2D.GetType().Name, floorSurfaceY));
                return sb.ToString();
            }

            Collider col3D = null;
            foreach (Collider c in ground.GetComponentsInChildren<Collider>())
            {
                if (col3D == null || c.bounds.max.y > col3D.bounds.max.y) col3D = c;
            }

            if (col3D != null)
            {
                floorSurfaceY = col3D.bounds.max.y;
                sb.AppendLine(string.Format(
                    "[TestRoom] Top-Y collider Ground lama ({0}, {1}) = {2:0.###} -> dipakai sebagai permukaan lantai.",
                    ground.name, col3D.GetType().Name, floorSurfaceY));
                return sb.ToString();
            }

            floorSurfaceY = DEFAULT_FLOOR_SURFACE_Y;
            sb.AppendLine(string.Format(
                "[TestRoom] Objek \"Ground\" tidak punya collider -> fallback Y = {0}.", floorSurfaceY));
            return sb.ToString();
        }

        /// <summary>
        /// Titik acuan horizontal ruangan: Player kalau ada, kalau tidak objek "Ground",
        /// kalau tidak ada 0. Ruangan dipusatkan di titik ini.
        /// </summary>
        private static string ReadHorizontalAnchor(Scene scene, out float anchorX)
        {
            var sb = new StringBuilder();

            GameObject player = FindByName(scene, "Player");
            if (player != null)
            {
                anchorX = player.transform.position.x;
                sb.AppendLine(string.Format(
                    "[TestRoom] Acuan X: Player di X = {0:0.###}.", anchorX));
                return sb.ToString();
            }

            GameObject ground = FindByName(scene, "Ground");
            if (ground != null)
            {
                Collider2D col2D = ground.GetComponentInChildren<Collider2D>();
                if (col2D != null)
                {
                    anchorX = col2D.bounds.center.x;
                    sb.AppendLine(string.Format(
                        "[TestRoom] Acuan X: \"Ground\" di X = {0:0.###}.", anchorX));
                    return sb.ToString();
                }
            }

            anchorX = 0f;
            sb.AppendLine("[TestRoom] Acuan X: fallback 0.");
            return sb.ToString();
        }

        /// <summary>
        /// Tilemap "Floor": baris atas floor_left / floor_mid / floor_right (permukaan jalan),
        /// di bawahnya stone_dark sampai setinggi FLOOR_HEIGHT_TILES baris.
        /// Collider composite + rigidbody static, layer Ground.
        /// </summary>
        private static void BuildFloor(GameObject gridGo, Dictionary<int, Tile> tiles)
        {
            GameObject floorGo = new GameObject(FLOOR_NAME);
            Undo.RegisterCreatedObjectUndo(floorGo, UNDO_NAME);
            ParentTo(floorGo, gridGo.transform);

            Tilemap map = EnsureComponent<Tilemap>(floorGo);
            TilemapRenderer renderer = EnsureComponent<TilemapRenderer>(floorGo);
            renderer.sortingOrder = SORT_FLOOR;
            floorGo.layer = ResolveGroundLayer();

            // Baris paling atas = permukaan jalan.
            int surfaceRow = FLOOR_HEIGHT_TILES - 1;

            // Baris permukaan: kiri = floor_left, kanan = floor_right, tengah = floor_mid.
            Tile[] surface = new Tile[ROOM_WIDTH_TILES];
            for (int x = 0; x < ROOM_WIDTH_TILES; x++)
            {
                if (x == 0) surface[x] = tiles[T_FLOOR_LEFT];
                else if (x == ROOM_WIDTH_TILES - 1) surface[x] = tiles[T_FLOOR_RIGHT];
                else surface[x] = tiles[T_FLOOR_MID];
            }
            map.SetTilesBlock(new BoundsInt(0, surfaceRow, 0, ROOM_WIDTH_TILES, 1, 1), surface);

            // Baris di bawahnya: stone_dark sampai dasar lantai.
            for (int y = 0; y < surfaceRow; y++)
            {
                Tile[] row = new Tile[ROOM_WIDTH_TILES];
                for (int x = 0; x < ROOM_WIDTH_TILES; x++) row[x] = tiles[T_STONE_DARK];
                map.SetTilesBlock(new BoundsInt(0, y, 0, ROOM_WIDTH_TILES, 1, 1), row);
            }

            // Collider: TilemapCollider2D digabung CompositeCollider2D, rigidbody static.
            EnsureComponent<Rigidbody2D>(floorGo).bodyType = RigidbodyType2D.Static;
            EnsureComponent<TilemapCollider2D>(floorGo).compositeOperation = Collider2D.CompositeOperation.Merge;
            EnsureComponent<CompositeCollider2D>(floorGo).geometryType = CompositeCollider2D.GeometryType.Polygons;
        }

        /// <summary>
        /// Tilemap "BackWall": dinding latar dari stone_a / stone_b selang-seling,
        /// beberapa stone_window, dan sedikit brick_a di sisi kanan. Tanpa collider.
        /// </summary>
        private static void BuildWall(GameObject gridGo, Dictionary<int, Tile> tiles)
        {
            GameObject wallGo = new GameObject(WALL_NAME);
            Undo.RegisterCreatedObjectUndo(wallGo, UNDO_NAME);
            ParentTo(wallGo, gridGo.transform);

            Tilemap map = EnsureComponent<Tilemap>(wallGo);
            TilemapRenderer renderer = EnsureComponent<TilemapRenderer>(wallGo);
            renderer.sortingOrder = SORT_WALL;

            int baseRow = FLOOR_HEIGHT_TILES;                 // dinding mulai tepat di atas lantai
            int brickStart = ROOM_WIDTH_TILES - BRICK_SECTION_COLUMNS;

            for (int row = 0; row < WALL_HEIGHT_TILES; row++)
            {
                int y = baseRow + row;
                Tile[] line = new Tile[ROOM_WIDTH_TILES];

                for (int x = 0; x < ROOM_WIDTH_TILES; x++)
                {
                    if (x >= brickStart)
                    {
                        // Sisi kanan: pasangan bata (brick_a / brick_b) selang-seling per baris.
                        line[x] = (row % 2 == 0) ? tiles[T_BRICK_A] : tiles[T_BRICK_B];
                    }
                    else
                    {
                        // Umum: batu selang-seling diagonal supaya tidak terlihat bergaris lurus.
                        line[x] = ((x + row) % 2 == 0) ? tiles[T_STONE_A] : tiles[T_STONE_B];
                    }
                }

                map.SetTilesBlock(new BoundsInt(0, y, 0, ROOM_WIDTH_TILES, 1, 1), line);
            }

            // Celah panah (stone_window) - tersebar, tidak rapat.
            foreach (Vector2Int cell in WINDOW_CELLS)
            {
                int x = cell.x;
                int y = baseRow + cell.y;
                if (x < 0 || x >= ROOM_WIDTH_TILES) continue;
                if (y < baseRow || y >= baseRow + WALL_HEIGHT_TILES) continue;
                map.SetTile(new Vector3Int(x, y, 0), tiles[T_STONE_WINDOW]);
            }
        }

        /// <summary>
        /// Pijakan tinggi: baris tile lantai (floor_left | floor_mid x3 | floor_right).
        /// Pijakan memakai Grid sendiri supaya tingginya bebas pecahan
        /// (mis. 2,5 tile) tanpa menggeser grid utama.
        /// Collider & layer sama seperti Floor.
        /// </summary>
        private static string BuildPlatform(GameObject root, float roomLeft, float floorSurfaceY,
                                            float cellUnits, Dictionary<int, Tile> tiles)
        {
            // Baris 0 = baris pijakan, jadi asal grid = permukaan pijakan - 1 sel.
            float platformSurfaceY = floorSurfaceY + PLATFORM_HEIGHT_TILES * cellUnits;
            Vector3 platformGridOrigin = new Vector3(roomLeft, platformSurfaceY - cellUnits, 0f);

            GameObject platGridGo = new GameObject(PLATFORM_GRID_NAME);
            Undo.RegisterCreatedObjectUndo(platGridGo, UNDO_NAME);
            ParentTo(platGridGo, root.transform);
            Grid platGrid = EnsureComponent<Grid>(platGridGo);
            platGrid.cellSize = new Vector3(cellUnits, cellUnits, 0f);
            platGrid.cellSwizzle = GridLayout.CellSwizzle.XYZ;
            platGrid.cellLayout = GridLayout.CellLayout.Rectangle;
            platGridGo.transform.position = platformGridOrigin;

            GameObject platGo = new GameObject(PLATFORM_NAME);
            Undo.RegisterCreatedObjectUndo(platGo, UNDO_NAME);
            ParentTo(platGo, platGridGo.transform);

            Tilemap map = EnsureComponent<Tilemap>(platGo);
            TilemapRenderer renderer = EnsureComponent<TilemapRenderer>(platGo);
            renderer.sortingOrder = SORT_FLOOR;
            platGo.layer = ResolveGroundLayer();

            Tile[] line = new Tile[PLATFORM_WIDTH_TILES];
            for (int i = 0; i < PLATFORM_WIDTH_TILES; i++)
            {
                if (i == 0) line[i] = tiles[T_FLOOR_LEFT];
                else if (i == PLATFORM_WIDTH_TILES - 1) line[i] = tiles[T_FLOOR_RIGHT];
                else line[i] = tiles[T_FLOOR_MID];
            }
            map.SetTilesBlock(new BoundsInt(PLATFORM_START_COL, 0, 0, PLATFORM_WIDTH_TILES, 1, 1), line);

            // Collider: sama persis dengan Floor.
            EnsureComponent<Rigidbody2D>(platGo).bodyType = RigidbodyType2D.Static;
            EnsureComponent<TilemapCollider2D>(platGo).compositeOperation = Collider2D.CompositeOperation.Merge;
            EnsureComponent<CompositeCollider2D>(platGo).geometryType = CompositeCollider2D.GeometryType.Polygons;

            return string.Format(
                "[TestRoom] Pijakan: lebar {0} tile (mulai kolom {1}), permukaan di Y = {2:0.###} " +
                "({3:0.##} tile di atas lantai Y = {4:0.###}).",
                PLATFORM_WIDTH_TILES, PLATFORM_START_COL, platformSurfaceY,
                PLATFORM_HEIGHT_TILES, floorSurfaceY);
        }

        /// <summary>
        /// Props: tong, peti, meriam di lantai; dua obor + spanduk di dinding;
        /// battlement (structures) di puncak dinding.
        /// Dasar sprite dihitung dari sprite.bounds, bukan dari pivot.
        /// </summary>
        private static string BuildProps(GameObject propsRoot, float roomLeft, float floorSurfaceY,
                                         float cellUnits, float worldPpu)
        {
            var sb = new StringBuilder();

            // --- Barang di lantai: dasar menempel permukaan lantai ---
            AddProp(sb, propsRoot, "Barrel", PROP_PATH_BARREL, SORT_FLOOR_PROP,
                    roomLeft + BARREL_X * cellUnits, floorSurfaceY, AttachMode.Bottom, 0f, worldPpu);
            AddProp(sb, propsRoot, "Crate", PROP_PATH_CRATE, SORT_FLOOR_PROP,
                    roomLeft + CRATE_X * cellUnits, floorSurfaceY, AttachMode.Bottom, 0f, worldPpu);
            AddProp(sb, propsRoot, "Cannon", PROP_PATH_CANNON, SORT_FLOOR_PROP,
                    roomLeft + CANNON_X * cellUnits, floorSurfaceY, AttachMode.Bottom, 0f, worldPpu);

            // --- Obor di dinding ---
            float torchY = floorSurfaceY + TORCH_MOUNT_Y * cellUnits;
            AddProp(sb, propsRoot, "Torch_L", PROP_PATH_TORCH, SORT_WALL_PROP,
                    roomLeft + TORCH_LEFT_X * cellUnits, torchY, AttachMode.Bottom, 0f, worldPpu);
            AddProp(sb, propsRoot, "Torch_R", PROP_PATH_TORCH, SORT_WALL_PROP,
                    roomLeft + TORCH_RIGHT_X * cellUnits, torchY, AttachMode.Bottom, 0f, worldPpu);

            // --- Spanduk menggantung di dinding (gantung dari atas) ---
            float bannerTopY = floorSurfaceY + BANNER_TOP_Y * cellUnits;
            AddProp(sb, propsRoot, "Banner", PROP_PATH_BANNER, SORT_WALL_PROP,
                    roomLeft + BANNER_X * cellUnits, bannerTopY, AttachMode.Top, 0f, worldPpu);

            // --- Battlement di puncak dinding, disusun rapat menutupi lebar ruangan ---
            // Set BATTLEMENT_COUNT = 0 untuk tidak memakai battlement sama sekali.
            if (BATTLEMENT_COUNT > 0)
            {
                float wallTopY = floorSurfaceY + WALL_HEIGHT_TILES * cellUnits;
                float roomWidth = ROOM_WIDTH_TILES * cellUnits;
                float step = roomWidth / BATTLEMENT_COUNT;
                for (int i = 0; i < BATTLEMENT_COUNT; i++)
                {
                    AddProp(sb, propsRoot, "Battlement_" + i, PROP_PATH_BATTLEMENT, SORT_BATTLEMENT,
                            roomLeft + step * (i + 0.5f), wallTopY, AttachMode.Bottom, step, worldPpu);
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Buat satu GameObject + SpriteRenderer untuk sebuah aset PNG.
        /// Posisi ditentukan dari sprite.bounds agar dasar sprite menempel permukaan.
        /// Skala sprite diseragamkan ke skala dunia (px -> unit) yang sama dengan tileset.
        /// </summary>
        private static void AddProp(StringBuilder sb, GameObject parent, string name, string path,
                                    int sortingOrder, float worldX, float worldY, AttachMode mode,
                                    float stretchWidth, float worldPpu)
        {
            Sprite sprite = LoadSprite(path);
            if (sprite == null)
            {
                sb.AppendLine("[TestRoom]   " + name + ": sprite gagal dimuat (" + path + ") - dilewati.");
                return;
            }

            GameObject go = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(go, UNDO_NAME);
            ParentTo(go, parent.transform);

            SpriteRenderer sr = EnsureComponent<SpriteRenderer>(go);
            sr.sprite = sprite;
            sr.sortingOrder = sortingOrder;

            // Normalisasi skala: sprite harus punya px->unit yang sama dengan tileset.
            // Faktor koreksi = PPU sprite / PPU dunia.
            float measuredPpu = MeasurePpu(sprite);
            float correction = measuredPpu > 0f ? measuredPpu / worldPpu : 1f;

            // Lebar yang dikehendaki (0 = pakai lebar natural, untuk strip yang diulang).
            float naturalWidth = sprite.bounds.size.x * correction;
            float scaleX = correction;
            if (stretchWidth > 0.0001f && naturalWidth > 0.0001f)
            {
                scaleX = stretchWidth / naturalWidth;
            }
            float scaleY = correction;

            // Dasar / atas sprite dihitung dari bounds (tidak bergantung pivot).
            float scaledMinY = sprite.bounds.min.y * scaleY;
            float scaledMaxY = sprite.bounds.max.y * scaleY;
            float scaledCenterX = sprite.bounds.center.x * scaleX;

            float posY = (mode == AttachMode.Top)
                ? worldY - scaledMaxY
                : worldY - scaledMinY;

            go.transform.localScale = new Vector3(scaleX, scaleY, 1f);
            go.transform.position = new Vector3(worldX - scaledCenterX, posY, 0f);

            sb.AppendLine(string.Format(
                "[TestRoom]   {0,-12}: PPU sprite {1:0.###} vs dunia {2:0.###} -> faktor x{3:0.####}{4}, " +
                "tinggi dunia {5:0.###} unit, sorting {6}.",
                name, measuredPpu, worldPpu, correction,
                Mathf.Approximately(correction, 1f) ? "" : "  <-- DIKOREKSI",
                sprite.bounds.size.y * scaleY, sortingOrder));
        }

        /// <summary>
        /// Langit: SpriteRenderer dari backgrounds/sky_dusk_480x270.png,
        /// dijadikan child Main Camera supaya selalu menutupi layar.
        /// Skala dihitung dari orthographic size + aspect kamera.
        /// </summary>
        private static string BuildSky()
        {
            var sb = new StringBuilder();

            Scene scene = SceneManager.GetActiveScene();
            Camera cam = FindMainCamera(scene);
            if (cam == null)
            {
                sb.AppendLine("[TestRoom] Langit: kamera utama tidak ditemukan - dilewati.");
                return sb.ToString();
            }

            Sprite sky = LoadSprite(SKY_PATH);
            if (sky == null)
            {
                sb.AppendLine("[TestRoom] Langit: sprite gagal dimuat (" + SKY_PATH + ") - dilewati.");
                return sb.ToString();
            }

            float orthoSize = cam.orthographicSize;
            float aspect = cam.aspect > 0.01f ? cam.aspect : 16f / 9f;
            if (!cam.orthographic)
            {
                // Perkiraan kasar untuk kamera perspektif (jarak acuan 10 unit).
                float distance = 10f;
                orthoSize = distance * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                sb.AppendLine(string.Format(
                    "[TestRoom] Langit: kamera perspektif - ortho size diestimasi {0:0.###}.", orthoSize));
            }

            float viewHeight = 2f * orthoSize;
            float viewWidth = viewHeight * aspect;

            // Skala liput: sky harus menutupi seluruh layar.
            float naturalWidth = Mathf.Max(sky.bounds.size.x, 0.0001f);
            float naturalHeight = Mathf.Max(sky.bounds.size.y, 0.0001f);
            float cover = Mathf.Max(viewWidth / naturalWidth, viewHeight / naturalHeight) * SKY_COVER_MARGIN;

            GameObject skyGo = new GameObject(SKY_NAME);
            Undo.RegisterCreatedObjectUndo(skyGo, UNDO_NAME);
            ParentTo(skyGo, cam.transform);

            SpriteRenderer sr = EnsureComponent<SpriteRenderer>(skyGo);
            sr.sprite = sky;
            sr.sortingOrder = SORT_SKY;

            skyGo.transform.localScale = new Vector3(cover, cover, 1f);
            // Pusatkan sprite pada sumbu kamera (mengabaikan pivot) dan taruh di depan bidang kamera.
            skyGo.transform.localPosition = new Vector3(
                -sky.bounds.center.x * cover,
                -sky.bounds.center.y * cover,
                1f);

            sb.AppendLine(string.Format(
                "[TestRoom] Langit: ortho {0:0.###}, aspect {1:0.###}, layar {2:0.###} x {3:0.###}, " +
                "sprite {4:0.###} x {5:0.###} unit (PPU {6:0.###}) -> skala liput x{7:0.####}.",
                orthoSize, aspect, viewWidth, viewHeight, naturalWidth, naturalHeight,
                MeasurePpu(sky), cover));

            return sb.ToString();
        }

        /// <summary>
        /// Matikan renderer objek "Ground" lama supaya kotak putihnya tidak menutupi
        /// lantai baru. Collider, posisi, dan layer TIDAK diubah.
        /// </summary>
        private static string DisableOldGroundRenderer(Scene scene)
        {
            var sb = new StringBuilder();

            GameObject ground = FindByName(scene, "Ground");
            if (ground == null)
            {
                sb.AppendLine("[TestRoom] Objek \"Ground\" tidak ada - tidak ada yang dimatikan.");
                return sb.ToString();
            }

            Renderer[] renderers = ground.GetComponentsInChildren<Renderer>(true);
            int count = 0;
            foreach (Renderer r in renderers)
            {
                if (!r.enabled) continue;
                Undo.RecordObject(r, UNDO_NAME);
                r.enabled = false;
                count++;
            }

            sb.AppendLine(string.Format(
                "[TestRoom] Renderer \"Ground\" lama dimatikan: {0} (collider & posisi tetap).", count));
            return sb.ToString();
        }

        /// <summary>
        /// Diagnostik: tinggi sprite Player di dunia vs tinggi pikselnya.
        /// Kalau PPU efektifnya beda dari tileset, skala props bisa tidak cocok dengan karakter.
        /// </summary>
        private static string ReportPlayerScale(Scene scene)
        {
            var sb = new StringBuilder();

            GameObject player = FindByName(scene, "Player");
            if (player == null)
            {
                sb.AppendLine("[TestRoom] Objek \"Player\" tidak ditemukan.");
                return sb.ToString();
            }

            SpriteRenderer sr = player.GetComponentInChildren<SpriteRenderer>();
            if (sr == null || sr.sprite == null)
            {
                sb.AppendLine("[TestRoom] Player tidak punya SpriteRenderer.");
                return sb.ToString();
            }

            float worldHeight = sr.bounds.size.y;
            float pixelHeight = sr.sprite.rect.height;
            float impliedPpu = worldHeight > 0.0001f ? pixelHeight / worldHeight : 0f;

            sb.AppendLine(string.Format(
                "[TestRoom] Player: {0} px tinggi, {1:0.###} unit di dunia -> PPU efektif {2:0.###}{3}",
                pixelHeight, worldHeight, impliedPpu,
                impliedPpu > 0f ? "" : "  (tidak bisa diukur)"));

            return sb.ToString();
        }

        // ================================ HELPER ================================

        private enum AttachMode { Bottom, Top }

        /// <summary>
        /// Parenting dengan undo, lalu reset transform lokal ke identitas supaya
        /// posisi world selalu dihitung eksplisit setelahnya.
        /// </summary>
        private static void ParentTo(GameObject child, Transform parent)
        {
            Undo.SetTransformParent(child.transform, parent, UNDO_NAME);
            child.transform.localPosition = Vector3.zero;
            child.transform.localRotation = Quaternion.identity;
            child.transform.localScale = Vector3.one;
        }

        /// <summary>
        /// Ambil komponen yang sudah ada, atau tambahkan (dengan Undo) kalau belum ada.
        /// Menghindari error "component already exists" dari AddComponent.
        /// </summary>
        private static T EnsureComponent<T>(GameObject go) where T : Component
        {
            T existing = go.GetComponent<T>();
            if (existing != null) return existing;
            return Undo.AddComponent<T>(go);
        }

        /// <summary>
        /// Hitung PPU efektif sebuah sprite dari lebar piksel dan lebar dunia sprite.
        /// </summary>
        private static float MeasurePpu(Sprite sprite)
        {
            if (sprite == null) return 0f;
            float worldWidth = sprite.bounds.size.x;
            if (worldWidth <= 0.0001f) return 0f;
            return sprite.rect.width / worldWidth;
        }

        /// <summary>
        /// Muat sprite dari PNG. Aset world di-import sebagai Sprite, jadi aset Texture
        /// (bukan Sprite) sengaja ditolak agar tidak tercipta Sprite non-persisten
        /// yang tidak bisa disimpan ke scene.
        /// </summary>
        private static Sprite LoadSprite(string path)
        {
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }

        private static int ResolveGroundLayer()
        {
            int layer = LayerMask.NameToLayer(GROUND_LAYER_NAME);
            return layer >= 0 ? layer : GROUND_LAYER_FALLBACK;
        }

        private static Camera FindMainCamera(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Camera cam = root.GetComponentInChildren<Camera>(true);
                if (cam != null && cam.CompareTag("MainCamera")) return cam;
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Camera cam = root.GetComponentInChildren<Camera>(true);
                if (cam != null && cam.name == "Main Camera") return cam;
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Camera cam = root.GetComponentInChildren<Camera>(true);
                if (cam != null) return cam;
            }

            return null;
        }

        /// <summary>
        /// Cari objek berdasarkan nama di scene aktif. Root-level lebih diprioritaskan
        /// supaya tidak salah ambil anak dengan nama mirip (mis. "GroundCheck" milik Player).
        /// </summary>
        private static GameObject FindByName(Scene scene, string name)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.name == name) return root;
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                Transform[] all = root.GetComponentsInChildren<Transform>(true);
                foreach (Transform t in all)
                {
                    if (t.name == name) return t.gameObject;
                }
            }
            return null;
        }

        private static Transform FindChildByName(Transform parent, string name)
        {
            foreach (Transform t in parent.GetComponentsInChildren<Transform>(true))
            {
                if (t != parent && t.name == name) return t;
            }
            return null;
        }

        /// <summary>
        /// Cari Grid milik scene (bukan milik build ini) supaya bisa dilaporkan,
        /// tanpa mengubahnya.
        /// </summary>
        private static GameObject FindLegacyGrid(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.GetComponent<Grid>() != null) return root;
            }
            return null;
        }
    }
}
#endif
