/*
 * wheelgun-mock — a scripted AMS2 / Project CARS 2 UDP telemetry source.
 *
 * This is the C replacement for the Python prototype that used to live in
 * crewchief_linux/ (``python3 -m crewchief_linux --mock``). It speaks the same
 * wire protocol as the real sims, so the telemetry session, the decoder and the
 * race engineer all run exactly as they do with a game attached — no game, no
 * Python, no dependencies beyond libm.
 *
 * Offsets are absolute inside a UDP payload and include the 12 byte header.
 * They come from SMS_UDP_Definitions.hpp (Project CARS 2 patch 5) and match
 * upstream's PCars2UDPTelemetryDataStruct.cs, which is what the port reads.
 *
 * Build:  make -C linux/mock        (or: cc -O2 -std=c11 -o wheelgun-mock wheelgun-mock.c -lm)
 * Run:    ./linux/mock/wheelgun-mock --port 5606
 */

#define _POSIX_C_SOURCE 200809L

#include <arpa/inet.h>
#include <errno.h>
#include <math.h>
#include <netdb.h>
#include <netinet/in.h>
#include <signal.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <time.h>
#include <unistd.h>

#define TELEMETRY_SIZE 559
#define RACE_DEFINITION_SIZE 308
#define TIMINGS_SIZE 1063
#define GAME_STATE_SIZE 24
#define TIMINGS_PARTICIPANTS_OFFSET 33
#define PARTICIPANT_INFO_SIZE 32

/* EUDPStreamerPacketHandlerType */
enum {
    PKT_TELEMETRY = 0,
    PKT_RACE_DEFINITION = 1,
    PKT_PARTICIPANTS = 2,
    PKT_TIMINGS = 3,
    PKT_GAME_STATE = 4,
    PKT_TIME_STATS = 7,
    PKT_VEHICLE_NAMES = 8
};

/* eSessionState / eGameState / eRaceState / eFlagColour */
enum { SESSION_RACE = 5 };
enum { GAME_INGAME_PLAYING = 2 };
enum { RACESTATE_NOT_STARTED = 1, RACESTATE_RACING = 2, RACESTATE_FINISHED = 3 };
enum { FLAG_NONE = 0, FLAG_YELLOW = 6 };

/* The scripted race. */
static const double TRACK_LENGTH_M = 4210.0;
static const double LAP_TIME_S = 36.0;
static const double FUEL_CAPACITY_L = 100.0;
static const double FUEL_START_L = 20.0;
static const double FUEL_PER_LAP_L = 3.1;
static const double YELLOW_FROM_S = 30.0;
static const double YELLOW_TO_S = 40.0;
static const double PI = 3.14159265358979323846;
static const int TOTAL_LAPS = 10;
static const int NUM_CARS = 12;
static const int PLAYER_INDEX = 4;

struct race_state {
    double elapsed;
    double fraction;
    double distance;
    double speed;
    double fuel_left;
    int lap;
    int position;
    int race_state;
    int flag;
    int finished;
};

static volatile sig_atomic_t stopping;
static uint32_t packet_number;
static unsigned long telemetry_sent;
static unsigned long timings_sent;

/* -- little endian writers ------------------------------------------------ */

static void put_u8(uint8_t *buffer, size_t offset, uint32_t value)
{
    buffer[offset] = (uint8_t)(value & 0xFFu);
}

static void put_u16(uint8_t *buffer, size_t offset, uint32_t value)
{
    buffer[offset] = (uint8_t)(value & 0xFFu);
    buffer[offset + 1] = (uint8_t)((value >> 8) & 0xFFu);
}

static void put_u32(uint8_t *buffer, size_t offset, uint32_t value)
{
    buffer[offset] = (uint8_t)(value & 0xFFu);
    buffer[offset + 1] = (uint8_t)((value >> 8) & 0xFFu);
    buffer[offset + 2] = (uint8_t)((value >> 16) & 0xFFu);
    buffer[offset + 3] = (uint8_t)((value >> 24) & 0xFFu);
}

static void put_i16(uint8_t *buffer, size_t offset, int value)
{
    put_u16(buffer, offset, (uint32_t)(uint16_t)(int16_t)value);
}

static void put_f32(uint8_t *buffer, size_t offset, float value)
{
    uint32_t bits;
    memcpy(&bits, &value, sizeof bits);
    put_u32(buffer, offset, bits);
}

static void put_text(uint8_t *buffer, size_t offset, size_t length, const char *text)
{
    size_t count = strlen(text);
    if (count > length) {
        count = length;
    }
    memset(buffer + offset, 0, length);
    memcpy(buffer + offset, text, count);
}

static void put_header(uint8_t *buffer, uint8_t packet_type)
{
    packet_number += 1;
    put_u32(buffer, 0, packet_number);  /* packetNumber */
    put_u32(buffer, 4, packet_number);  /* categoryPacketNumber */
    put_u8(buffer, 8, 0);               /* partialPacketIndex */
    put_u8(buffer, 9, 0);               /* partialPacketNumber */
    put_u8(buffer, 10, packet_type);    /* packetType */
    put_u8(buffer, 11, 2);              /* packetVersion */
}

/* -- the scripted race ---------------------------------------------------- */

static void compute_state(double elapsed, struct race_state *state)
{
    const double race_time = TOTAL_LAPS * LAP_TIME_S;
    double whole_lap = floor(elapsed / LAP_TIME_S);

    memset(state, 0, sizeof *state);
    state->elapsed = elapsed;
    state->lap = (int)(1.0 + whole_lap);
    if (state->lap > TOTAL_LAPS) {
        state->lap = TOTAL_LAPS;
    }

    if (elapsed < race_time) {
        state->fraction = fmin(1.0, fmod(elapsed, LAP_TIME_S) / LAP_TIME_S);
    } else {
        state->fraction = 1.0;
    }
    state->finished = elapsed >= race_time;

    state->distance = state->fraction * TRACK_LENGTH_M;
    state->speed = 90.0 + 170.0 * pow(fabs(sin(PI * state->fraction * 4.0)), 0.8);
    state->fuel_left = FUEL_START_L - FUEL_PER_LAP_L * ((double)(state->lap - 1) + state->fraction);
    if (state->fuel_left < 0.0) {
        state->fuel_left = 0.0;
    }

    if (elapsed < 4.0 * LAP_TIME_S) {
        state->position = 5;
    } else {
        state->position = 3;
    }

    if (state->finished) {
        state->race_state = RACESTATE_FINISHED;
    } else if (elapsed < 3.0) {
        state->race_state = RACESTATE_NOT_STARTED;
    } else {
        state->race_state = RACESTATE_RACING;
    }

    state->flag = (elapsed >= YELLOW_FROM_S && elapsed <= YELLOW_TO_S) ? FLAG_YELLOW : FLAG_NONE;
}

/* -- packet builders ------------------------------------------------------ */

static size_t build_telemetry(const struct race_state *state, uint8_t *packet)
{
    int gear = (int)(state->speed / 45.0);
    int front_left = 96 + state->lap * 4;
    int wear = 40 + state->lap * 22;
    double phase = fmod(state->fraction, 0.25);

    if (gear < 1) {
        gear = 1;
    }
    if (gear > 6) {
        gear = 6;
    }
    if (front_left > 125) {
        front_left = 125;
    }
    if (wear > 255) {
        wear = 255;
    }

    memset(packet, 0, TELEMETRY_SIZE);
    put_header(packet, PKT_TELEMETRY);

    put_u8(packet, 12, (uint32_t)PLAYER_INDEX);          /* viewedParticipantIndex */
    put_u8(packet, 17, 0x02);                            /* carFlags: engine running */
    put_u8(packet, 28, (uint32_t)FUEL_CAPACITY_L);       /* fuelCapacity, litres */
    put_u8(packet, 29, phase < 0.18 ? 0 : 200);          /* brake */
    put_u8(packet, 30, phase < 0.18 ? 255 : 40);         /* throttle */
    put_f32(packet, 32, (float)(state->fuel_left / FUEL_CAPACITY_L)); /* fuelLevel, 0..1 */
    put_f32(packet, 36, (float)(state->speed / 3.6));    /* speed, metres per second */
    put_u16(packet, 40, (uint32_t)(3000.0 + (state->speed / 260.0) * 4500.0)); /* rpm */
    put_u16(packet, 42, 8000);                           /* maxRpm */
    put_u8(packet, 45, (uint32_t)((6 << 4) | gear));     /* gear + gear count */

    /* tyreTemp: front left, front right, rear left, rear right */
    put_u8(packet, 176, (uint32_t)front_left);
    put_u8(packet, 177, 102);
    put_u8(packet, 178, 98);
    put_u8(packet, 179, 100);

    /* tyreWear, same wheel order */
    put_u8(packet, 196, (uint32_t)wear);
    put_u8(packet, 197, (uint32_t)wear);
    put_u8(packet, 198, (uint32_t)wear);
    put_u8(packet, 199, (uint32_t)wear);

    /* brakeTempCelsius */
    put_i16(packet, 208, 420 + state->lap * 20);
    put_i16(packet, 210, 430 + state->lap * 20);
    put_i16(packet, 212, 300);
    put_i16(packet, 214, 305);

    put_text(packet, 378, 40, "Soft");                   /* tyreCompound */
    put_u32(packet, 555, (uint32_t)(state->elapsed * 1000.0)); /* tickCount */

    return TELEMETRY_SIZE;
}

static size_t build_timings(const struct race_state *state, uint8_t *packet)
{
    double remaining = 700.0 - state->elapsed;
    int index;

    if (remaining < 0.0) {
        remaining = 0.0;
    }

    memset(packet, 0, TIMINGS_SIZE);
    put_header(packet, PKT_TIMINGS);
    put_u8(packet, 12, (uint32_t)NUM_CARS);       /* numParticipants */
    put_f32(packet, 17, (float)remaining);        /* eventTimeRemaining */
    put_f32(packet, 21, 0.0F);                    /* splitTimeAhead */
    put_f32(packet, 25, 0.0F);                    /* splitTimeBehind */
    put_f32(packet, 29, 0.0F);                    /* splitTime */
    put_u16(packet, 1057, 0xFFFF);                /* localParticipantIndex: unknown */

    for (index = 0; index < NUM_CARS; index += 1) {
        size_t base = TIMINGS_PARTICIPANTS_OFFSET + (size_t)index * PARTICIPANT_INFO_SIZE;
        double distance;
        double current_time = state->fraction * LAP_TIME_S;
        int position;
        int lap;
        int sector = (int)(state->fraction * 3.0);

        if (index == PLAYER_INDEX) {
            position = state->position;
            distance = state->distance;
            lap = state->lap;
        } else {
            /* Cars are spaced roughly 45 m apart, which is about 0.6 s at racing
             * speed — close enough to trigger the spotter calls. */
            int slot = index - PLAYER_INDEX;
            int offset;

            position = state->position + slot;
            if (position < 1) {
                position = 1;
            }
            if (position > NUM_CARS) {
                position = NUM_CARS;
            }
            offset = state->position - position;
            distance = fmod(state->distance + (double)offset * 45.0, TRACK_LENGTH_M);
            if (distance < 0.0) {
                distance += TRACK_LENGTH_M;
            }
            lap = state->lap + ((offset > 0 && state->distance < 45.0 * (double)offset) ? 1 : 0);
        }

        if (sector > 2) {
            sector = 2;
        }

        /* sWorldPosition and sOrientation stay zero: only position by distance,
         * race position, sector, flags and lap data are read over UDP. */
        put_u16(packet, base + 12, (uint32_t)((int)distance % (int)TRACK_LENGTH_M));
        /* bit 7 marks the participant as active, which upstream merges first */
        put_u8(packet, base + 14, (uint32_t)((position & 0x7F) | 0x80));
        put_u8(packet, base + 15, (uint32_t)((sector) & 0x07));
        put_u8(packet, base + 16, index == PLAYER_INDEX ? (uint32_t)(state->flag << 2) : 0);
        put_u8(packet, base + 17, 0);                       /* pitModeSchedule */
        put_u16(packet, base + 18, (uint32_t)index);        /* carIndex */
        put_u8(packet, base + 20, (uint32_t)(state->race_state & 0x7F));
        put_u8(packet, base + 21, (uint32_t)lap);
        put_f32(packet, base + 22, (float)current_time);
        put_f32(packet, base + 26, (float)fmod(current_time, LAP_TIME_S / 3.0));
    }

    return TIMINGS_SIZE;
}

static size_t build_race_definition(uint8_t *packet)
{
    memset(packet, 0, RACE_DEFINITION_SIZE);
    put_header(packet, PKT_RACE_DEFINITION);
    put_f32(packet, 44, (float)TRACK_LENGTH_M);
    put_text(packet, 48, 64, "Mock Raceway");    /* trackLocation */
    put_text(packet, 112, 64, "Grand Prix");     /* trackVariation */
    put_u16(packet, 304, (uint32_t)TOTAL_LAPS);  /* lapsTimeInEvent */
    return RACE_DEFINITION_SIZE;
}

static size_t build_game_state(uint8_t *packet)
{
    memset(packet, 0, GAME_STATE_SIZE);
    put_header(packet, PKT_GAME_STATE);
    put_u8(packet, 14, (uint32_t)((SESSION_RACE << 4) | GAME_INGAME_PLAYING));
    put_u8(packet, 15, 24);  /* ambientTemperature */
    put_u8(packet, 16, 31);  /* trackTemperature */
    return GAME_STATE_SIZE;
}

/* -- plumbing ------------------------------------------------------------- */

static double now_seconds(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec + (double)ts.tv_nsec / 1e9;
}

static void on_signal(int signal_number)
{
    (void)signal_number;
    stopping = 1;
}

static void usage(FILE *stream)
{
    fprintf(stream,
            "wheelgun-mock — scripted AMS2 / Project CARS 2 UDP race, no game needed\n"
            "\n"
            "  --port <port>       udp port to send to (default 5606)\n"
            "  --host <address>    address to send to (default 127.0.0.1)\n"
            "  --rate <hz>         telemetry rate (default 20)\n"
            "  --duration <secs>   exit after this long (default: run until Ctrl-C)\n"
            "  --help              this text\n"
            "\n"
            "The race is fixed: 10 laps of a 4.21 km track, 12 cars, you start P5 and\n"
            "finish P3, with a yellow flag between 30 s and 40 s.\n");
}

int main(int argc, char **argv)
{
    static uint8_t telemetry[TELEMETRY_SIZE];
    static uint8_t timings[TIMINGS_SIZE];
    static uint8_t race_definition[RACE_DEFINITION_SIZE];
    static uint8_t game_state[GAME_STATE_SIZE];

    const char *host = "127.0.0.1";
    int port = 5606;
    double rate = 20.0;
    double duration = -1.0;
    double started;
    double next_tick;
    double next_slow;
    struct addrinfo hints;
    struct addrinfo *targets = NULL;
    char port_text[16];
    int rc;
    int fd;
    int i;

    for (i = 1; i < argc; i += 1) {
        int has_value = i + 1 < argc;
        if (strcmp(argv[i], "--port") == 0 && has_value) {
            port = (int)strtol(argv[++i], NULL, 10);
        } else if (strcmp(argv[i], "--host") == 0 && has_value) {
            host = argv[++i];
        } else if (strcmp(argv[i], "--rate") == 0 && has_value) {
            rate = strtod(argv[++i], NULL);
        } else if (strcmp(argv[i], "--duration") == 0 && has_value) {
            duration = strtod(argv[++i], NULL);
        } else if (strcmp(argv[i], "--help") == 0 || strcmp(argv[i], "-h") == 0) {
            usage(stdout);
            return 0;
        } else {
            fprintf(stderr, "unknown or incomplete argument: %s\n\n", argv[i]);
            usage(stderr);
            return 2;
        }
    }

    if (port < 1 || port > 65535) {
        fprintf(stderr, "invalid port %d\n", port);
        return 2;
    }
    if (rate <= 0.0) {
        fprintf(stderr, "invalid rate %f\n", rate);
        return 2;
    }

    memset(&hints, 0, sizeof hints);
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_DGRAM;
    snprintf(port_text, sizeof port_text, "%d", port);

    rc = getaddrinfo(host, port_text, &hints, &targets);
    if (rc != 0) {
        fprintf(stderr, "could not resolve %s: %s\n", host, gai_strerror(rc));
        return 1;
    }

    fd = socket(targets->ai_family, targets->ai_socktype, targets->ai_protocol);
    if (fd < 0) {
        fprintf(stderr, "could not open a udp socket: %s\n", strerror(errno));
        freeaddrinfo(targets);
        return 1;
    }

    signal(SIGINT, on_signal);
    signal(SIGTERM, on_signal);

    printf("wheelgun-mock: %d laps of Mock Raceway to %s:%d at %.0f Hz — Ctrl-C to stop\n",
           TOTAL_LAPS, host, port, rate);
    fflush(stdout);

    started = now_seconds();
    next_tick = started;
    next_slow = started;

    while (!stopping) {
        double elapsed = now_seconds() - started;
        double interval = 1.0 / rate;
        struct race_state state;
        size_t length;

        if (duration >= 0.0 && elapsed >= duration) {
            break;
        }

        compute_state(elapsed, &state);

        length = build_telemetry(&state, telemetry);
        if (sendto(fd, telemetry, length, 0, targets->ai_addr, targets->ai_addrlen) > 0) {
            telemetry_sent += 1;
        }

        length = build_timings(&state, timings);
        if (sendto(fd, timings, length, 0, targets->ai_addr, targets->ai_addrlen) > 0) {
            timings_sent += 1;
        }

        if (now_seconds() >= next_slow) {
            length = build_race_definition(race_definition);
            sendto(fd, race_definition, length, 0, targets->ai_addr, targets->ai_addrlen);
            next_slow = now_seconds() + 5.0;
        }

        /* One tick per 5 s also carries the session/weather packet. */
        if (fabs(fmod(elapsed, 5.0)) < interval) {
            length = build_game_state(game_state);
            sendto(fd, game_state, length, 0, targets->ai_addr, targets->ai_addrlen);
        }

        next_tick += interval;
        {
            double wait = next_tick - now_seconds();
            if (wait > 0.0) {
                struct timespec pause;
                pause.tv_sec = (time_t)wait;
                pause.tv_nsec = (long)((wait - (double)pause.tv_sec) * 1e9);
                nanosleep(&pause, NULL);
            } else {
                next_tick = now_seconds();
            }
        }
    }

    close(fd);
    freeaddrinfo(targets);

    printf("stopped. sent %lu telemetry packets and %lu timings packets\n",
           telemetry_sent, timings_sent);
    return 0;
}
