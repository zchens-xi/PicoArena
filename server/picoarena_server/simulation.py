"""Transport-agnostic combat simulation: demo bot AI & authoritative orb physics."""

from __future__ import annotations

import math
import random
from typing import Callable, List, Optional

from .math3d import quat_from_look_dir, quat_rotate_vec
from .models import EnergyOrb
from .protocol import (
    BLUE_MAX_Z,
    BLUE_MIN_Z,
    COURT_WALL_MAX_Y,
    COURT_WALL_MAX_Z,
    COURT_WALL_MIN_Z,
    FIRE_STRUCT,
    HIT_STRUCT,
    MSG_FIRE,
    MSG_HIT,
    MSG_POSE,
    POSE_STRUCT,
    RED_MAX_Z,
    RED_MIN_Z,
    STATE_PLAYING,
    TEAM_BLUE,
    clamp,
    encode_client_id_8,
)
from .room import ArenaRoom

RelayCallback = Callable[[ArenaRoom, str, bytes], None]
BroadcastCallback = Callable[[ArenaRoom, bytes], None]


def tick_demo_bots(
    room: ArenaRoom,
    dt: float,
    now: float,
    on_relay: Optional[RelayCallback] = None,
) -> None:
    """Advance AI demo bots in a room; emits binary UDP payloads via on_relay when provided."""
    del dt  # Kinematic curve driven by monotonic time + bot_phase
    bots = [p for p in room.players.values() if p.is_bot]
    if not bots:
        return

    has_real_clients = any((not p.is_bot and p.addr is not None) for p in room.players.values())

    for bot in bots:
        t = now + bot.bot_phase
        active_play = room.state == STATE_PLAYING and bot.alive

        # Natural HADO strafing + depth weaving + crouch dodge
        strafe_amp = 1.25 if active_play else 0.45
        depth_amp = 0.55 if active_play else 0.20
        x = clamp(bot.bot_home_x + math.sin(t * 1.15) * strafe_amp, -2.55, 2.55)
        if bot.team == TEAM_BLUE:
            z = clamp(bot.bot_home_z + math.cos(t * 0.85) * depth_amp, BLUE_MIN_Z + 0.4, BLUE_MAX_Z)
        else:
            z = clamp(bot.bot_home_z + math.cos(t * 0.85) * depth_amp, RED_MIN_Z, RED_MAX_Z - 0.35)
        crouch = 0.22 * max(0.0, math.sin(t * 1.9 + 0.7)) if active_play else 0.0
        y = 1.62 - crouch + math.sin(t * 2.6) * 0.04
        bot.head_pos = [x, y, z]

        # Pick nearest living opponent to track with full 3D head quaternion
        enemies = [p for p in room.players.values() if p.team != bot.team and p.alive]
        if enemies:
            target = min(
                enemies,
                key=lambda e: (e.head_pos[0] - x) ** 2 + (e.head_pos[2] - z) ** 2,
            )
            tx = target.head_pos[0] + math.sin(t * 2.1) * 0.14
            ty = target.head_pos[1] - 0.18 + math.cos(t * 1.7) * 0.08
            tz = target.head_pos[2]
            bot.head_rot = quat_from_look_dir(tx - x, ty - y, tz - z)
        else:
            look_z = 3.2 if bot.team == TEAM_BLUE else -0.6
            bot.head_rot = quat_from_look_dir(math.sin(t * 0.7) * 1.2 - x, -0.06, look_z - z)

        # Periodic holographic shield defense (react to incoming enemy orbs!)
        incoming_threat = False
        if active_play:
            for orb in room.orbs:
                if orb.team == bot.team:
                    continue
                odx = bot.head_pos[0] - orb.pos[0]
                odz = bot.head_pos[2] - orb.pos[2]
                dist_sq = odx * odx + odz * odz
                if dist_sq < 6.5 and (odx * orb.direction[0] + odz * orb.direction[2]) > 0.25:
                    incoming_threat = True
                    break

        if active_play and incoming_threat and now >= bot.bot_shield_cd_until and not bot.shield_active:
            bot.shield_active = True
            bot.bot_shield_until = now + 1.35
            bot.bot_shield_cd_until = now + 4.2
        elif bot.shield_active and now >= bot.bot_shield_until:
            bot.shield_active = False

        fwd = quat_rotate_vec(bot.head_rot, (0.0, 0.0, 1.0))
        if bot.shield_active:
            bot.shield_pos = [
                bot.head_pos[0] + fwd[0] * 0.82,
                max(0.85, bot.head_pos[1] - 0.12 + fwd[1] * 0.82),
                bot.head_pos[2] + fwd[2] * 0.82,
            ]
            bot.shield_rot = list(bot.head_rot)

        # Fire energy orbs during PLAYING
        if active_play and enemies and now >= bot.bot_next_fire:
            charged = random.random() < 0.28
            right = quat_rotate_vec(bot.head_rot, (1.0, 0.0, 0.0))
            origin = [
                bot.head_pos[0] + right[0] * 0.22 + fwd[0] * 0.35,
                bot.head_pos[1] - 0.10 + fwd[1] * 0.35,
                bot.head_pos[2] + right[2] * 0.22 + fwd[2] * 0.35,
            ]
            aim = [
                fwd[0] + random.uniform(-0.06, 0.06),
                fwd[1] + random.uniform(-0.04, 0.04),
                fwd[2] + random.uniform(-0.06, 0.06),
            ]
            room.spawn_orb(bot, origin, aim, charged, bot.team, from_bot=True)
            bot.bot_next_fire = now + random.uniform(0.95, 1.85)

            if has_real_clients and on_relay is not None:
                fseq = bot.bot_fire_seq
                bot.bot_fire_seq += 1
                fpkt = FIRE_STRUCT.pack(
                    MSG_FIRE,
                    bot.slot,
                    encode_client_id_8(bot.client_id),
                    fseq,
                    origin[0], origin[1], origin[2],
                    aim[0], aim[1], aim[2],
                    1 if charged else 0,
                    bot.team,
                )
                on_relay(room, bot.client_id, fpkt)

        # Stream bot POSE to real UDP clients so headsets see live bots in 3D
        if has_real_clients and on_relay is not None:
            pseq = bot.bot_seq
            bot.bot_seq += 1
            ppkt = POSE_STRUCT.pack(
                MSG_POSE,
                bot.slot,
                encode_client_id_8(bot.client_id),
                pseq,
                bot.head_pos[0], bot.head_pos[1], bot.head_pos[2],
                bot.head_rot[0], bot.head_rot[1], bot.head_rot[2], bot.head_rot[3],
                1 if bot.shield_active else 0,
                bot.shield_pos[0], bot.shield_pos[1], bot.shield_pos[2],
                bot.shield_rot[0], bot.shield_rot[1], bot.shield_rot[2], bot.shield_rot[3],
                int(clamp(bot.petals, 0, 255)),
                int(bot.ko),
            )
            on_relay(room, bot.client_id, ppkt)


def tick_orbs(
    room: ArenaRoom,
    dt: float,
    now: float,
    on_broadcast: Optional[BroadcastCallback] = None,
) -> bool:
    """Advance orb trajectories and resolve shield/bot collisions; returns True if match state changed."""
    if not room.orbs:
        return False
    state_changed = False
    remaining: List[EnergyOrb] = []

    for orb in room.orbs:
        orb.age += dt
        if orb.age >= orb.ttl:
            continue

        orb.pos[0] += orb.direction[0] * orb.speed * dt
        orb.pos[1] += orb.direction[1] * orb.speed * dt
        orb.pos[2] += orb.direction[2] * orb.speed * dt
        orb.trail.append(list(orb.pos))

        # Out-of-arena boundary check
        if (
            abs(orb.pos[0]) > 4.6
            or orb.pos[1] < 0.05
            or orb.pos[1] > COURT_WALL_MAX_Y
            or orb.pos[2] < COURT_WALL_MIN_Z
            or orb.pos[2] > COURT_WALL_MAX_Z
        ):
            continue

        consumed = False
        for target in room.players.values():
            if target.team == orb.team or not target.alive:
                continue

            # Check shield intercept
            if target.shield_active:
                sdx = orb.pos[0] - target.shield_pos[0]
                sdy = orb.pos[1] - target.shield_pos[1]
                sdz = orb.pos[2] - target.shield_pos[2]
                if (sdx * sdx + sdy * sdy + sdz * sdz) <= 0.62 * 0.62:
                    room.add_impact(orb.pos, "shield", target.team, ttl=0.4)
                    consumed = True
                    break

            # Check body hit (resolve if shooter OR target is a demo bot)
            if orb.from_bot or target.is_bot:
                torso_y = max(0.75, target.head_pos[1] - 0.34)
                bdx = orb.pos[0] - target.head_pos[0]
                bdy = orb.pos[1] - torso_y
                bdz = orb.pos[2] - target.head_pos[2]
                hit_r = 0.56 if orb.charged else 0.44
                if (bdx * bdx + bdy * bdy * 0.65 + bdz * bdz) <= hit_r * hit_r:
                    attacker = room.players.get(orb.owner_id)
                    dmg = 2 if orb.charged else 1
                    if room.apply_authoritative_hit(attacker, target, dmg, now):
                        state_changed = True
                        if on_broadcast is not None:
                            hit_pkt = HIT_STRUCT.pack(
                                MSG_HIT,
                                orb.owner_slot,
                                encode_client_id_8(target.client_id),
                                orb.orb_id,
                                dmg,
                            )
                            on_broadcast(room, hit_pkt)
                    consumed = True
                    break

        if not consumed:
            remaining.append(orb)

    room.orbs = remaining
    return state_changed
