#ifndef PETIT_PLANET_CORE_H
#define PETIT_PLANET_CORE_H

#include <stdint.h>
#include <stddef.h>

#ifdef __cplusplus
extern "C" {
#endif

/*
 * ABI v2 (Standard RC rectification):
 *   PpConfigFields grew from 36 to 40 bytes by appending int32_t multi_instance_count;
 *   bit 7 of flags selects the Standard-only opt-in multi-account launch.
 * Every struct passes struct_size first and mismatches return PP_ERR_STRUCT_SIZE before any read
 * or write. The host checks pp_abi_version() against its compiled expectation and refuses to run
 * with a mismatched core (old host + new DLL is fail-fast; new host + old DLL shows a clear error).
 */
#define PP_ABI_VERSION 2u
#define PP_CONFIG_FIELDS_V1_SIZE 36u
#define PP_CONFIG_FIELDS_V2_SIZE 40u

/* Stable status / error codes (0 = OK, negative = error) */
typedef int32_t PpStatus;
#define PP_OK                    0
#define PP_ERR_INVALID_ARG      -1
#define PP_ERR_NULL_PTR         -2
#define PP_ERR_BUFFER_TOO_SMALL -3
#define PP_ERR_STRUCT_SIZE      -4
#define PP_ERR_IO               -5
#define PP_ERR_CANCELLED        -6
#define PP_ERR_NOT_FOUND        -7
#define PP_ERR_CONFLICT         -8
#define PP_ERR_ACCESS_DENIED    -9
#define PP_ERR_INVALID_STATE    -10
#define PP_ERR_NEEDS_CONFIRM    -11
#define PP_ERR_FAILED           -12
#define PP_ERR_PANIC            -99

/* EngineState values */
#define PP_ENGINE_IDLE             0u
#define PP_ENGINE_LAUNCHING        1u
#define PP_ENGINE_INITIALIZING     2u
#define PP_ENGINE_MONITORING       3u
#define PP_ENGINE_MONITORING_ERROR 4u
#define PP_ENGINE_USER_STOPPED     5u
#define PP_ENGINE_GAME_EXITED      6u
#define PP_ENGINE_DISPOSING        7u
#define PP_ENGINE_DISPOSED         8u

/* WindowMode values */
#define PP_WINDOW_UNCHANGED   0
#define PP_WINDOW_WINDOWED    1
#define PP_WINDOW_BORDERLESS  2
#define PP_WINDOW_FULL_WINDOW 3
#define PP_WINDOW_EXCLUSIVE   4

/* WindowVisibility values */
#define PP_VIS_UNKNOWN     0u
#define PP_VIS_VISIBLE     1u
#define PP_VIS_NOT_VISIBLE 2u

/* StatusSeverity values */
#define PP_SEV_INFO    0u
#define PP_SEV_WARNING 1u
#define PP_SEV_ERROR   2u

/* Config SaveOutcome values */
#define PP_SAVE_NOT_WRITTEN                   0u
#define PP_SAVE_COMMITTED                     1u
#define PP_SAVE_COMMITTED_CLEANUP_FAILED      2u
#define PP_SAVE_DISPLACED_CONFLICT_RESTORED   3u
#define PP_SAVE_DISPLACED_CONFLICT_UNRESTORED 4u
#define PP_SAVE_VERIFICATION_PENDING          5u

/* Config string field IDs */
#define PP_CFG_STR_GAME_PATH     0u
#define PP_CFG_STR_LAUNCH_ARGS   1u
#define PP_CFG_STR_MONITOR_ID    2u
#define PP_CFG_STR_MAIN_LANGUAGE 3u
#define PP_CFG_STR_LITE_LANGUAGE 4u
#define PP_CFG_STR_INSTANCE_FPS_BASE 100u /* + zero-based row (0..9), empty follows global */

/* Config boolean flags bitmask */
#define PP_CFG_FLAG_CUSTOM_MODE      (1u << 0)
#define PP_CFG_FLAG_CHANGE_DESKTOP   (1u << 1)
#define PP_CFG_FLAG_AUTO_CLOSE       (1u << 2)
#define PP_CFG_FLAG_REDUCE_BG        (1u << 3)
#define PP_CFG_FLAG_AUTO_ATTACH      (1u << 4)
#define PP_CFG_FLAG_MIN_ON_LAUNCH    (1u << 5)
#define PP_CFG_FLAG_MIN_TO_TRAY      (1u << 6)
#define PP_CFG_FLAG_UNLOCK_MULTI_INSTANCE (1u << 7)
/* Opt-out: clear means the built-in in-process FPS agent is enabled (default). */
#define PP_CFG_FLAG_FPS_AGENT_DISABLED (1u << 8)

/* HUD ConnectionState values */
#define PP_HUD_CONN_DISCONNECTED  0u
#define PP_HUD_CONN_CONNECTING    1u
#define PP_HUD_CONN_INITIALIZING  2u
#define PP_HUD_CONN_CONNECTED     3u
#define PP_HUD_CONN_UNSUPPORTED   4u
#define PP_HUD_CONN_ACCESS_DENIED 5u
#define PP_HUD_CONN_ERROR         6u

/* HUD Visibility values */
#define PP_HUD_VIS_UNKNOWN 0u
#define PP_HUD_VIS_SHOWN   1u
#define PP_HUD_VIS_HIDDEN  2u
#define PP_HUD_VIS_PARTIAL 3u

/* Opaque handles (owned by Rust, freed via paired destroy/free function) */
typedef struct PpGateHandle        PpGateHandle;
typedef struct PpConfigHandle      PpConfigHandle;
typedef struct PpEngineHandle      PpEngineHandle;
typedef struct PpHudSettingsHandle PpHudSettingsHandle;
typedef struct PpHudManagerHandle  PpHudManagerHandle;

/* Callback signatures (never called while holding internal locks; never after destroy) */
typedef void     (*PpVoidCallback)(void* user_data);
typedef uint32_t (*PpConfirmCallback)(const char* message_utf8, uint32_t message_len, void* user_data);
typedef void     (*PpStateCallback)(uint32_t new_state, void* user_data);
typedef void     (*PpStatusCallback)(const char* message_utf8, uint32_t message_len, uint32_t severity, uint64_t generation, void* user_data);

typedef struct PpEngineCallbacks {
    uint32_t         struct_size;
    uint32_t         reserved;
    PpStateCallback  on_state_changed;
    PpStatusCallback on_status_reported;
    PpVoidCallback   on_game_exited;
    void*            user_data;
} PpEngineCallbacks;

typedef struct PpConfigFields {
    uint32_t struct_size;
    int32_t  target_fps;
    int32_t  window_mode;
    int32_t  width;
    int32_t  height;
    int32_t  refresh;
    int32_t  priority;
    int32_t  background_fps;
    uint32_t flags;
    int32_t  multi_instance_count;
} PpConfigFields;

typedef struct PpSaveInfo {
    uint32_t struct_size;
    uint32_t outcome;
    uint32_t write_blocked;
    uint32_t reserved;
} PpSaveInfo;

typedef struct PpMonitorInfo {
    uint32_t struct_size;
    uint32_t primary;
    int32_t  bounds_x;
    int32_t  bounds_y;
    int32_t  bounds_w;
    int32_t  bounds_h;
    int32_t  work_x;
    int32_t  work_y;
    int32_t  work_w;
    int32_t  work_h;
    int32_t  current_width;
    int32_t  current_height;
    int32_t  current_hz;
    int32_t  current_bits;
    int32_t  current_flags;
    char     id[256];
    char     device_name[64];
    char     label[256];
} PpMonitorInfo;

typedef struct PpGameCandidate {
    uint32_t struct_size;
    uint32_t pid;
    uint32_t parent_pid;
    uint32_t reserved;
    int64_t  created_filetime;
} PpGameCandidate;

typedef struct PpModuleResult {
    uint32_t struct_size;
    uint32_t state;
    int32_t  win32_error;
    uint32_t module_size;
    uint64_t base_address;
} PpModuleResult;

typedef struct PpEngineSnapshot {
    uint32_t struct_size;
    uint32_t state;
    uint32_t is_running;
    uint32_t is_initialized;
    uint32_t is_attached;
    uint32_t can_retry;
    uint32_t close_after_exit;
    uint32_t active_pid;
    uint32_t active_fps_rva;
    int32_t  target_fps;
    int32_t  effective_fps;
    int32_t  session_background_fps;
    uint32_t visibility_state;
    uint32_t reserved;
    uint64_t session_generation;
} PpEngineSnapshot;

typedef struct PpHudState {
    uint32_t struct_size;
    uint32_t connection_state;
    uint32_t has_snapshot;
    uint32_t self_check_ok;
    uint32_t active_pid;
    uint32_t desired;
    uint32_t observed;
    int32_t  hud_targets;
    int32_t  valid_targets;
    int32_t  zero_alpha;
    int32_t  hotkey_vk;
    int32_t  hotkey_mods;
    uint64_t active_created;
    uint64_t rewrites;
} PpHudState;

/* === ABI & Version === */
uint32_t pp_abi_version(void);
/* Optional components: 1 = multiple instances, 2 = HUD. Does not load the library. */
PpStatus pp_component_verify(uint32_t kind);
PpStatus pp_product_version(char* out_buf, uint32_t cap, uint32_t* out_len);

/* === Lifetime & Single-Instance Gate === */
PpStatus pp_lifetime_init_isolated(const char* test_root_utf8);
uint32_t pp_lifetime_is_isolated(void);
PpStatus pp_lifetime_config_path(char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_lifetime_acquire_gate(PpGateHandle** out_gate, uint32_t* out_is_owner);
PpStatus pp_lifetime_listen_activate(PpGateHandle* gate, PpVoidCallback cb, void* user_data);
PpStatus pp_lifetime_unlisten_activate(PpGateHandle* gate);
void     pp_lifetime_release_gate(PpGateHandle* gate);

/* === Logging, Redaction & Log Reader === */
PpStatus pp_log_get_path(char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_log_set_path_for_test(const char* path_utf8);
void     pp_log_write(uint32_t level, const char* category_utf8, const char* message_utf8, int32_t win32_error);
PpStatus pp_redact_paths(const char* input_utf8, char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_log_clean_body(const char* input_utf8, char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_log_load_rows(const char* log_path_utf8, uint32_t source_mode, char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_log_export_safe(const char* dest_path_utf8, const char* log_path_utf8, const char* text_utf8,
                            char* err_buf, uint32_t err_cap, uint32_t* err_len);

/* === Configuration === */
PpStatus pp_config_load_interactive(PpConfirmCallback prefer_shared_cb, void* user_data,
                                    PpConfigHandle** out_cfg,
                                    char* warn_buf, uint32_t warn_cap, uint32_t* warn_len,
                                    char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_config_load_path(const char* path_utf8, PpConfigHandle** out_cfg,
                             char* warn_buf, uint32_t warn_cap, uint32_t* warn_len);
PpConfigHandle* pp_config_snapshot(const PpConfigHandle* cfg);
void     pp_config_free(PpConfigHandle* cfg);
PpStatus pp_config_get_fields(const PpConfigHandle* cfg, PpConfigFields* out_fields);
PpStatus pp_config_set_fields(PpConfigHandle* cfg, const PpConfigFields* fields);
PpStatus pp_config_get_string(const PpConfigHandle* cfg, uint32_t field_id,
                              char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_config_set_string(PpConfigHandle* cfg, uint32_t field_id, const char* val_utf8);
PpStatus pp_config_try_apply_game_path(PpConfigHandle* cfg, const char* input_utf8, uint32_t* out_applied);
PpStatus pp_config_save(PpConfigHandle* cfg, PpSaveInfo* out_info,
                        char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_config_save_options(PpConfigHandle* owner, PpConfigHandle* draft, PpSaveInfo* out_info,
                                char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_config_save_language(PpConfigHandle* owner, uint32_t is_lite, const char* tag_utf8,
                                 PpConfigHandle* open_draft, PpSaveInfo* out_info,
                                 char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_config_preserve_draft(const PpConfigHandle* cfg,
                                  char* feedback_buf, uint32_t feedback_cap, uint32_t* feedback_len,
                                  char* path_buf, uint32_t path_cap, uint32_t* path_len);
PpStatus pp_config_matches_existing_copy(const PpConfigHandle* cfg, const char* existing_path_utf8,
                                         uint32_t* out_matches,
                                         char* name_buf, uint32_t name_cap, uint32_t* name_len);
PpStatus pp_config_get_last_save_info(const PpConfigHandle* cfg, PpSaveInfo* out_info,
                                      char* cleanup_buf, uint32_t cleanup_cap, uint32_t* cleanup_len,
                                      char* reason_buf, uint32_t reason_cap, uint32_t* reason_len,
                                      char* draft_buf, uint32_t draft_cap, uint32_t* draft_len,
                                      char* backup_buf, uint32_t backup_cap, uint32_t* backup_len);
PpStatus pp_config_apply_options(PpConfigHandle* cfg, const char* monitor_id_utf8,
                                 int32_t mode, uint32_t custom, int32_t width, int32_t height, int32_t hz,
                                 uint32_t desktop, int32_t priority, uint32_t auto_close,
                                 uint32_t reduce_bg, int32_t bg_fps,
                                 char* err_buf, uint32_t err_cap, uint32_t* err_len);

/* === Display & Discovery === */
PpStatus pp_display_recover(char* msg_buf, uint32_t msg_cap, uint32_t* msg_len);
/* Initialize EVERY element.struct_size to sizeof(PpMonitorInfo).
 * NULL/zero queries return required count. No partial writes on errors. */
PpStatus pp_display_list_monitors(PpMonitorInfo* out_items, uint32_t max_items, uint32_t* out_count);
PpStatus pp_display_launch_args(const PpConfigHandle* cfg,
                                char* out_buf, uint32_t cap, uint32_t* out_len,
                                char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_validate_game_path(const char* raw_utf8,
                               char* out_buf, uint32_t cap, uint32_t* out_len,
                               char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_describe_engine(const char* game_path_utf8, int32_t* out_severity,
                            char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_discover_installation(char* out_buf, uint32_t cap, uint32_t* out_len);
PpStatus pp_discover_find_single(PpGameCandidate* out_candidate, uint32_t* out_found,
                                 uint32_t* out_module_state,
                                 char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_discover_inspect_module(const PpGameCandidate* candidate, PpModuleResult* out_result,
                                    char* msg_buf, uint32_t msg_cap, uint32_t* msg_len);
PpStatus pp_session_try_step(const char* text_utf8, int32_t delta, int32_t* out_target);
PpStatus pp_session_parse_int(const char* text_utf8, int32_t min_val, int32_t max_val, int32_t* out_val);

/* === FPS Unlocker Engine === */
PpStatus pp_engine_create(const PpEngineCallbacks* callbacks, PpEngineHandle** out_engine);
void     pp_engine_destroy(PpEngineHandle* engine);
PpStatus pp_engine_set_target_fps(PpEngineHandle* engine, int32_t fps);
/* Additive ABI v2: edition 0=Standard (sibling DLL), 1=Lite (embedded compressed agent). */
PpStatus pp_engine_set_runtime_context(PpEngineHandle* engine, uint32_t edition,
                                       uint32_t hud_enabled, uint32_t multi_enabled);
PpStatus pp_engine_get_snapshot(const PpEngineHandle* engine, PpEngineSnapshot* out_snap,
                                char* display_buf, uint32_t display_cap, uint32_t* display_len,
                                char* game_key_buf, uint32_t key_cap, uint32_t* key_len);
PpStatus pp_engine_get_last_warnings(const PpEngineHandle* engine,
                                     uint64_t* out_rec_gen, char* rec_buf, uint32_t rec_cap, uint32_t* rec_len,
                                     uint64_t* out_pri_gen, char* pri_buf, uint32_t pri_cap, uint32_t* pri_len);
PpStatus pp_engine_start_launch(PpEngineHandle* engine,
                                const char* game_path_utf8, const char* launch_args_utf8,
                                const char* approved_identity_utf8, const PpConfigHandle* request_cfg,
                                const volatile uint32_t* cancel_flag, uint32_t* out_created,
                                char* prompt_id_buf, uint32_t prompt_id_cap, uint32_t* prompt_id_len,
                                char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_engine_attach(PpEngineHandle* engine,
                          const PpGameCandidate* candidate, const char* selected_path_utf8,
                          uint32_t automatic, const char* approval_utf8,
                          const PpConfigHandle* request_cfg, const volatile uint32_t* cancel_flag,
                          char* prompt_id_buf, uint32_t prompt_id_cap, uint32_t* prompt_id_len,
                          char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_engine_retry_monitoring(PpEngineHandle* engine,
                                    char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_engine_check_tracked_exited(PpEngineHandle* engine, uint32_t* out_exited);
PpStatus pp_engine_end_failed(PpEngineHandle* engine,
                              char* key_buf, uint32_t key_cap, uint32_t* key_len);
/* Generation-bound additive variant: out_ended=0 if the session generation changed. */
PpStatus pp_engine_end_failed_generation(PpEngineHandle* engine, uint64_t generation,
                                         uint32_t* out_ended,
                                         char* key_buf, uint32_t key_cap, uint32_t* key_len);
PpStatus pp_engine_stop_monitoring(PpEngineHandle* engine, uint32_t* out_stopped,
                                   char* rec_buf, uint32_t rec_cap, uint32_t* rec_len);
/* Generation-bound additive variant: out_matched=0 means a newer generation was left untouched. */
PpStatus pp_engine_stop_monitoring_generation(PpEngineHandle* engine, uint64_t generation,
                                              uint32_t* out_matched, uint32_t* out_stopped,
                                              char* rec_buf, uint32_t rec_cap, uint32_t* rec_len);
/* Direct child only. Unknown=0, confirmed exit=1, requested/unconfirmed=2, failed=3. */
/* Only after normal close timed out and the user explicitly confirmed. */
PpStatus pp_engine_force_confirmed(PpEngineHandle* engine, uint64_t generation, uint32_t* out_result);
PpStatus pp_engine_decline_force(PpEngineHandle* engine, uint64_t generation);
/* 0 unverified, 1 foreground target verified, 2 could not restore safely */
PpStatus pp_engine_restoration(PpEngineHandle* engine, uint64_t generation, uint32_t* outcome);
PpStatus pp_engine_close_session(PpEngineHandle* engine, uint64_t generation, uint32_t* out_result);
/* Compatibility boolean, 1 only on confirmed exit. */
PpStatus pp_engine_close_game(PpEngineHandle* engine, uint32_t* out_closed);

/* === Main-Edition-Only HUD Settings & Session Manager === */
PpStatus pp_hud_settings_load(const char* path_utf8, PpHudSettingsHandle** out_settings,
                              char* warn_buf, uint32_t warn_cap, uint32_t* warn_len);
void     pp_hud_settings_free(PpHudSettingsHandle* settings);
PpStatus pp_hud_settings_get(const PpHudSettingsHandle* settings,
                             int32_t* out_vk, int32_t* out_mods, uint32_t* out_blocked);
PpStatus pp_hud_settings_save(PpHudSettingsHandle* settings, int32_t vk, int32_t mods,
                              char* err_key_buf, uint32_t err_key_cap, uint32_t* err_key_len,
                              char* err_detail_buf, uint32_t err_detail_cap, uint32_t* err_detail_len,
                              char* cleanup_key_buf, uint32_t cleanup_key_cap, uint32_t* cleanup_key_len,
                              char* cleanup_detail_buf, uint32_t cleanup_detail_cap, uint32_t* cleanup_detail_len);
PpStatus pp_hud_validate_hotkey(int32_t vk, int32_t mods, intptr_t hwnd,
                                char* err_buf, uint32_t err_cap, uint32_t* err_len,
                                char* warn_buf, uint32_t warn_cap, uint32_t* warn_len);
PpStatus pp_hud_manager_create(const char* pipe_prefix_utf8, PpHudManagerHandle** out_mgr);
void     pp_hud_manager_destroy(PpHudManagerHandle* mgr);
void     pp_hud_manager_sync_session(PpHudManagerHandle* mgr, const char* game_key_utf8);
void     pp_hud_manager_detach_local(PpHudManagerHandle* mgr);
PpStatus pp_hud_manager_get_state(const PpHudManagerHandle* mgr, PpHudState* out_state,
                                  char* err_buf, uint32_t err_cap, uint32_t* err_len);
PpStatus pp_hud_manager_connect_or_sync(PpHudManagerHandle* mgr,
                                        const char* game_key_utf8, const char* dll_path_utf8,
                                        int32_t hotkey_vk, int32_t hotkey_mods,
                                        uint32_t allow_inject, const volatile uint32_t* cancel_flag);
PpStatus pp_hud_manager_refresh(PpHudManagerHandle* mgr, const volatile uint32_t* cancel_flag);
PpStatus pp_hud_manager_set_hidden(PpHudManagerHandle* mgr, uint32_t hide, const volatile uint32_t* cancel_flag);
PpStatus pp_hud_manager_toggle_safe(PpHudManagerHandle* mgr, const volatile uint32_t* cancel_flag);
PpStatus pp_hud_manager_push_hotkey(PpHudManagerHandle* mgr, int32_t vk, int32_t mods, const volatile uint32_t* cancel_flag);

#ifdef __cplusplus
}
#endif

#endif /* PETIT_PLANET_CORE_H */
