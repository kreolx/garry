export const PROTOCOL_VERSION = 1;
export const CLIENT_BUILD = 'winter-hogsmeade-client-1.0.0';

export const TILE_SIZE_PX = 32;
export const CHUNK_SIZE_TILES = 128;
export const CHUNK_SIZE_PX = TILE_SIZE_PX * CHUNK_SIZE_TILES;
export const ROAD_WIDTH_TILES = 4;
export const ROAD_START_TILE = (CHUNK_SIZE_TILES - ROAD_WIDTH_TILES) / 2;
export const ROAD_END_TILE_EXCLUSIVE = ROAD_START_TILE + ROAD_WIDTH_TILES;
export const DISTRICT_SIZE_CHUNKS = 4;

export const PLAYER_RADIUS_PX = 10;
// Mirrors Hogsmeade.Contracts.ProtocolConstants.PlayerSpeedPxPerSecond.
export const PLAYER_SPEED_PX_PER_SEC = 170;
// Mirrors the server-side broom speed multiplier (Hogsmeade.Contracts.ProtocolConstants).
export const BROOM_SPEED_MULTIPLIER = 1.5;
export const MAX_INPUT_HZ = 30;
// Server SnowballCooldownMs is 500ms; keep a safety margin so client never triggers RateLimited.
export const SNOWBALL_COOLDOWN_MS = 550;
export const BARKEEPER_INTERACTION_RANGE_PX = 80;
export const SNAPSHOT_INTERPOLATION_MS = 120;
export const HEARTBEAT_INTERVAL_MS = 5_000;
export const HEARTBEAT_TIMEOUT_MS = 15_000;
export const MAX_CHUNK_CACHE_ENTRIES = 48;
export const MAX_DPR = 2;
