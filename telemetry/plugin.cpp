#include <winsock2.h>
#include <windows.h>
#include <cstdio>
#include <cstring>
#include <locale.h>
#include <type_traits>
#include "scssdk_telemetry.h"
#include "eurotrucks2/scssdk_eut2.h"
#include "common/scssdk_telemetry_truck_common_channels.h"

namespace {
SOCKET socket_handle = INVALID_SOCKET;
sockaddr_in destination{};
_locale_t wire_locale{};
bool paused = true;
bool speed_available = false;
float rpm, speed, throttle, input_throttle, brake, vertical, longitudinal, chassis_wear;
int gear;
unsigned retarder, surface;
bool motor_brake, left, right;
unsigned long long last_sent;

void send_frame(bool force)
{
    if (socket_handle == INVALID_SOCKET) return;
    const auto now = GetTickCount64();
    if (!force && now - last_sent < 15) return;
    last_sent = now;
    char data[320]{};
    const int size = _snprintf_s_l(data, sizeof data, _TRUNCATE,
        "HE1 %llu %d %.4f %.4f %.4f %.4f %d %d %u %d %d %.4f %.4f %.6f %u %.4f",
        wire_locale, now, !paused && speed_available, rpm, speed, throttle, brake,
        gear, motor_brake, retarder, left, right, vertical, longitudinal, chassis_wear, surface, input_throttle);
    if (size > 0 && size < sizeof data)
        sendto(socket_handle, data, size, 0,
            reinterpret_cast<const sockaddr*>(&destination), sizeof destination);
}

SCSAPI_VOID on_event(scs_event_t event, const void*, scs_context_t)
{
    if (event == SCS_TELEMETRY_EVENT_paused) {
        paused = true;
        speed_available = false;
        send_frame(true);
    } else if (event == SCS_TELEMETRY_EVENT_started) {
        paused = false;
    } else {
        send_frame(false);
    }
}

template<typename T> SCSAPI_VOID scalar(scs_string_t, scs_u32_t, const scs_value_t* value, scs_context_t target)
{
    T result{};
    if (value) {
        if constexpr (sizeof(T) == sizeof(bool)) result = value->value_bool.value != 0;
        else if constexpr (std::is_same_v<T, float>) result = value->value_float.value;
        else if constexpr (std::is_same_v<T, int>) result = value->value_s32.value;
        else result = value->value_u32.value;
    }
    *static_cast<T*>(target) = result;
}

SCSAPI_VOID on_speed(scs_string_t, scs_u32_t, const scs_value_t* value, scs_context_t)
{
    speed_available = value != nullptr;
    speed = value ? value->value_float.value : 0;
}

SCSAPI_VOID on_accel(scs_string_t, scs_u32_t, const scs_value_t* value, scs_context_t)
{
    vertical = value ? value->value_fvector.y : 0;
    longitudinal = value ? value->value_fvector.z : 0;
}

void close_transport()
{
    if (socket_handle != INVALID_SOCKET) {
        closesocket(socket_handle);
        socket_handle = INVALID_SOCKET;
    }
    if (wire_locale) {
        _free_locale(wire_locale);
        wire_locale = nullptr;
    }
    WSACleanup();
}
}

SCSAPI_RESULT scs_telemetry_init(
    scs_u32_t version, const scs_telemetry_init_params_t* base)
{
    if (version != SCS_TELEMETRY_VERSION_1_00 && version != SCS_TELEMETRY_VERSION_1_01)
        return SCS_RESULT_unsupported;
    const auto* sdk = static_cast<const scs_telemetry_init_params_v100_t*>(base);
    if (!sdk->common.game_id || std::strcmp(sdk->common.game_id, SCS_GAME_ID_EUT2) != 0)
        return SCS_RESULT_unsupported;
    WSADATA wsa{};
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) return SCS_RESULT_generic_error;
    socket_handle = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
    wire_locale = _create_locale(LC_NUMERIC, "C");
    unsigned long nonblocking = 1;
    if (socket_handle == INVALID_SOCKET || !wire_locale ||
        ioctlsocket(socket_handle, FIONBIO, &nonblocking) != 0) {
        close_transport();
        return SCS_RESULT_generic_error;
    }

    destination.sin_family = AF_INET;
    destination.sin_port = htons(38726);
    destination.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    paused = true;
    speed_available = false;
    last_sent = 0;
    const auto flags = SCS_TELEMETRY_CHANNEL_FLAG_no_value;
    const auto bind = [&](const char* name, scs_value_type_t type, auto* target, unsigned index = SCS_U32_NIL) {
        using T = std::remove_pointer_t<decltype(target)>;
        if (sdk->register_for_channel(name, index, type, flags, scalar<T>, target) != SCS_RESULT_ok)
            sdk->common.log(SCS_LOG_TYPE_warning, name);
    };
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_engine_rpm, SCS_VALUE_TYPE_float, &rpm);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_effective_throttle, SCS_VALUE_TYPE_float, &throttle);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_input_throttle, SCS_VALUE_TYPE_float, &input_throttle);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_effective_brake, SCS_VALUE_TYPE_float, &brake);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_engine_gear, SCS_VALUE_TYPE_s32, &gear);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_motor_brake, SCS_VALUE_TYPE_bool, &motor_brake);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_retarder_level, SCS_VALUE_TYPE_u32, &retarder);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_light_lblinker, SCS_VALUE_TYPE_bool, &left);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_light_rblinker, SCS_VALUE_TYPE_bool, &right);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_wear_chassis, SCS_VALUE_TYPE_float, &chassis_wear);
    bind(SCS_TELEMETRY_TRUCK_CHANNEL_wheel_substance, SCS_VALUE_TYPE_u32, &surface, 0);
    sdk->register_for_channel(SCS_TELEMETRY_TRUCK_CHANNEL_local_linear_acceleration,
        SCS_U32_NIL, SCS_VALUE_TYPE_fvector, flags, on_accel, nullptr);
    if (sdk->register_for_channel(SCS_TELEMETRY_TRUCK_CHANNEL_speed, SCS_U32_NIL,
        SCS_VALUE_TYPE_float, flags | SCS_TELEMETRY_CHANNEL_FLAG_each_frame, on_speed, nullptr) != SCS_RESULT_ok ||
        sdk->register_for_event(SCS_TELEMETRY_EVENT_frame_end, on_event, nullptr) != SCS_RESULT_ok ||
        sdk->register_for_event(SCS_TELEMETRY_EVENT_paused, on_event, nullptr) != SCS_RESULT_ok ||
        sdk->register_for_event(SCS_TELEMETRY_EVENT_started, on_event, nullptr) != SCS_RESULT_ok) {
        close_transport();
        return SCS_RESULT_generic_error;
    }
    return SCS_RESULT_ok;
}

SCSAPI_VOID scs_telemetry_shutdown()
{
    paused = true;
    send_frame(true);
    close_transport();
}