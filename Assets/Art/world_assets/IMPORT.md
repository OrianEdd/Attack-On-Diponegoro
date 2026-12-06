# World assets: benteng senja

Semua aset sudah diperkecil dan diredupkan agar sepadan dengan sprite Rusdi (tinggi sekitar 81 px).
Skala: 1 tile = 32 px. Struktur = 0.5x dari file asli. Props: tong = 40 px tinggi.

## Isi
- tileset_fortress_32.png : sprite sheet 6 kolom x 2 baris, tiap sel 32x32
- tiles/                  : tile yang sama, satu file per tile (urutan di tiles/_order.txt)
- props/                  : barrel, crate, torch, cannon, banner
- structures/             : battlement, gerbang, pijakan kayu, tangga tali, jembatan tali, scaffolding, dll
- backgrounds/            : sky_dusk_480x270.png
- preview_room.png        : contoh ruangan (mockup, bukan screenshot Unity)

## Urutan tile di sheet (kiri ke kanan, atas ke bawah)
Baris 1: stone_a, stone_b, stone_window, brick_a, brick_b, plaster_damaged
Baris 2: moss, floor_mid, floor_left, floor_right, stone_dark, (kosong)

Catatan pemakaian:
- stone_a, stone_b, stone_dark, brick_a, brick_b : bisa diulang ke segala arah (sudah dibuat menyambung)
- floor_mid : diulang ke samping saja. floor_left / floor_right : ujung kiri / kanan lantai
- stone_window : celah panah, jangan diulang rapat
- moss dan plaster_damaged : untuk hiasan, bukan untuk mengisi seluruh dinding

## Import di Unity (tiap PNG)
- Texture Type: Sprite (2D and UI)
- Filter Mode: Point (no filter)
- Compression: None
- Pixels Per Unit: SAMAKAN dengan sprite Rusdi
- Khusus tileset_fortress_32.png: Sprite Mode = Multiple, lalu Sprite Editor > Slice > Grid By Cell Size 32x32

## Ukuran grid Tilemap
Cell Size = 32 / PixelsPerUnit
- PPU 32  -> cell 1 x 1
- PPU 64  -> cell 0.5 x 0.5
- PPU 100 -> cell 0.32 x 0.32
Cek PPU Rusdi: klik sprite Rusdi di Project, lihat Inspector.

## Layer
Taruh Tilemap lantai dan dinding yang bisa dipijak di layer Ground, supaya
deathblowBlockerLayers dan pengecekan tanah mengenainya.
