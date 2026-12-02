"""Authoritative 3v3 room state machine (transport-agnostic domain layer)."""

from __future__ import annotations

import collections
import math
import random
import time
from typing import Any, Callable, Deque, Dict, List, Optional, Tuple

from .models import (
    EnergyOrb,
    ImpactEffect,
    PlayerState,
    RoomRules,
    default_spawn_pose,
)
from .protocol import (
    DEFAULT_COUNTDOWN_SEC,
    MAX_PLAYERS_PER_ROOM,
    RESPAWN_DELAY_SEC,
    STATE_COUNTDOWN,
    STATE_PLAYING,
    STATE_SUMMARY,
    STATE_WAITING,
    TEAM_BLUE,
    TEAM_RED,
    clamp,
    normalize_client_id,
)


class ArenaRoom:
    def __init__(self, code: str, rules: Optional[RoomRules] = None) -> None:
        self.code = code
        self.rules = rules or RoomRules()
        self.state = STATE_WAITING
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1

        self.players: Dict[str, PlayerState] = {}
        self.orbs: List[EnergyOrb] = []
        self.impacts: List[ImpactEffect] = []
        self.events: Deque[Dict[str, Any]] = collections.deque(maxlen=12)

        self._next_orb_id = 1
        self._next_effect_id = 1
        self._bot_counter = 1
        self._seen_fire: Deque[Tuple[str, int]] = collections.deque(maxlen=512)
        self._seen_fire_set: set[Tuple[str, int]] = set()
        self._seen_hit: Deque[Tuple[str, str, int]] = collections.deque(maxlen=512)
        self._seen_hit_set: set[Tuple[str, str, int]] = set()
        self.kicked_until: Dict[str, float] = {}
        self.created_at = time.monotonic()

    def push_event(self, text: str, kind: str = "info") -> None:
        self.events.append({
            "t": round(time.time(), 2),
            "kind": kind,
            "text": text,
        })

    def team_counts(self) -> Tuple[int, int]:
        blue = sum(1 for p in self.players.values() if p.team == TEAM_BLUE)
        red = sum(1 for p in self.players.values() if p.team == TEAM_RED)
        return blue, red

    def find_free_slot(self, team: int) -> Optional[int]:
        used = {p.slot for p in self.players.values()}
        candidates = (0, 1, 2) if team == TEAM_BLUE else (3, 4, 5)
        for s in candidates:
            if s not in used:
                return s
        return None

    def pick_team_and_slot(self, requested_team: Optional[int]) -> Optional[Tuple[int, int]]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED):
            slot = self.find_free_slot(requested_team)
            if slot is not None:
                return requested_team, slot
            # Requested team is full -> fall back to the other team
            other = 1 - requested_team
            slot = self.find_free_slot(other)
            return (other, slot) if slot is not None else None
        blue, red = self.team_counts()
        pref = TEAM_BLUE if blue <= red else TEAM_RED
        slot = self.find_free_slot(pref)
        if slot is not None:
            return pref, slot
        other = 1 - pref
        slot = self.find_free_slot(other)
        return (other, slot) if slot is not None else None

    def add_or_update_player(
        self,
        client_id: str,
        name: str,
        device: str,
        requested_team: Optional[int],
        addr: Optional[Tuple[str, int]],
        now: float,
        is_bot: bool = False,
    ) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        if not cid:
            return None
        dev = "PC" if str(device or "").upper() == "PC" else "PICO"
        clean_name = (str(name or "").strip() or f"{dev}-{cid[:4]}")[:24]

        existing = self.players.get(cid)
        if existing is not None:
            existing.name = clean_name
            existing.device = dev
            if addr is not None:
                existing.addr = addr
            existing.last_seen = now
            if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED) and requested_team != existing.team:
                new_slot = self.find_free_slot(requested_team)
                if new_slot is not None:
                    existing.team = requested_team
                    existing.slot = new_slot
            return existing

        picked = self.pick_team_and_slot(requested_team)
        if picked is None:
            return None
        team, slot = picked
        head_pos, head_rot = default_spawn_pose(team, slot)
        player = PlayerState(
            client_id=cid,
            name=clean_name,
            device=dev,
            team=team,
            slot=slot,
            addr=addr,
            is_bot=is_bot,
            petals=self.rules.max_petals,
            ko=0,
            alive=True,
            head_pos=head_pos,
            head_rot=head_rot,
            last_seen=now,
            bot_home_x=head_pos[0],
            bot_home_z=head_pos[2],
            bot_next_fire=now + random.uniform(0.6, 1.8),
        )
        self.players[cid] = player
        team_label = "BLUE" if team == TEAM_BLUE else "RED"
        self.push_event(f"{clean_name} ({dev}) joined {team_label} [Slot {slot}]", "join")
        return player

    def remove_player(self, client_id: str) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        player = self.players.pop(cid, None)
        if player is not None:
            self.push_event(f"{player.name} left room {self.code}", "leave")
        return player

    def switch_team(self, client_id: str, target_team: Optional[int] = None) -> bool:
        cid = normalize_client_id(client_id)
        player = self.players.get(cid)
        if player is None:
            return False
        want = (1 - player.team) if (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)) else int(target_team)
        if want == player.team:
            return True
        new_slot = self.find_free_slot(want)
        if new_slot is None:
            return False
        player.team = want
        player.slot = new_slot
        if player.is_bot or self.state == STATE_WAITING:
            pos, rot = default_spawn_pose(want, new_slot)
            player.head_pos = pos
            player.head_rot = rot
            player.bot_home_x = pos[0]
            player.bot_home_z = pos[2]
        team_label = "BLUE" if want == TEAM_BLUE else "RED"
        self.push_event(f"{player.name} switched to {team_label} [Slot {new_slot}]", "info")
        return True

    def find_player_by_addr(self, addr: Tuple[str, int]) -> Optional[PlayerState]:
        for p in self.players.values():
            if not p.is_bot and p.addr == addr:
                return p
        return None

    def find_player_by_slot(self, slot: int) -> Optional[PlayerState]:
        for p in self.players.values():
            if p.slot == slot:
                return p
        return None

    def mark_fire_seen(self, sender_id: str, seq: int) -> bool:
        key = (sender_id, seq)
        if key in self._seen_fire_set:
            return False
        if len(self._seen_fire) == self._seen_fire.maxlen:
            old = self._seen_fire.popleft()
            self._seen_fire_set.discard(old)
        self._seen_fire.append(key)
        self._seen_fire_set.add(key)
        return True

    def mark_hit_seen(self, attacker_key: str, victim_id: str, seq: int) -> bool:
        key = (attacker_key, victim_id, seq)
        if key in self._seen_hit_set:
            return False
        if len(self._seen_hit) == self._seen_hit.maxlen:
            old = self._seen_hit.popleft()
            self._seen_hit_set.discard(old)
        self._seen_hit.append(key)
        self._seen_hit_set.add(key)
        return True

    def spawn_orb(
        self,
        owner: PlayerState,
        origin: List[float],
        direction: List[float],
        charged: bool,
        team: int,
        from_bot: bool = False,
    ) -> EnergyOrb:
        dx, dy, dz = direction
        mag = math.sqrt(dx * dx + dy * dy + dz * dz)
        if mag < 1e-5:
            norm_dir = [0.0, 0.0, 1.0 if team == TEAM_BLUE else -1.0]
        else:
            norm_dir = [dx / mag, dy / mag, dz / mag]
        speed = self.rules.orb_speed * (1.15 if charged else 0.75)
        orb = EnergyOrb(
            orb_id=self._next_orb_id,
            owner_id=owner.client_id,
            owner_slot=owner.slot,
            team=team,
            charged=charged,
            pos=list(origin),
            direction=norm_dir,
            speed=speed,
            from_bot=from_bot,
        )
        orb.trail.append(list(origin))
        self._next_orb_id += 1
        self.orbs.append(orb)
        if len(self.orbs) > 64:
            self.orbs = self.orbs[-64:]
        return orb

    def add_impact(self, pos: List[float], kind: str, team: int, ttl: float = 0.55) -> None:
        eff = ImpactEffect(
            effect_id=self._next_effect_id,
            pos=list(pos),
            kind=kind,
            team=team,
            age=0.0,
            ttl=ttl,
        )
        self._next_effect_id += 1
        self.impacts.append(eff)
        if len(self.impacts) > 32:
            self.impacts = self.impacts[-32:]

    def start_match(self, countdown: float = DEFAULT_COUNTDOWN_SEC) -> None:
        now = time.monotonic()
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.time_left = float(self.rules.duration)
        self.countdown = max(0.0, float(countdown))
        self.orbs.clear()
        self.impacts.clear()
        self._seen_fire.clear()
        self._seen_fire_set.clear()
        self._seen_hit.clear()
        self._seen_hit_set.clear()
        for p in self.players.values():
            p.petals = self.rules.max_petals
            p.ko = 0
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            p.last_seen = now
        self.state = STATE_COUNTDOWN if self.countdown > 0.0 else STATE_PLAYING
        self.push_event(
            f"Match starting ({self.rules.duration}s, {self.rules.max_petals} petals, first to {self.rules.win_ko} K.O.)",
            "match",
        )

    def reset_match(self) -> None:
        now = time.monotonic()
        self.state = STATE_WAITING
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.orbs.clear()
        self.impacts.clear()
        for p in self.players.values():
            p.petals = self.rules.max_petals
            p.ko = 0
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            p.last_seen = now
        self.push_event("Room reset to WAITING", "match")

    def apply_rules(self, new_rules: RoomRules) -> None:
        self.rules = new_rules
        if self.state == STATE_WAITING:
            self.time_left = float(self.rules.duration)
            for p in self.players.values():
                p.petals = self.rules.max_petals
        else:
            for p in self.players.values():
                p.petals = min(p.petals, self.rules.max_petals)
        self.push_event(
            f"Rules updated: {new_rules.max_petals}P / {new_rules.shield_hp}SH / {new_rules.duration}s / {new_rules.orb_speed}m/s / {new_rules.win_ko}KO",
            "info",
        )

    def apply_authoritative_hit(
        self,
        attacker: Optional[PlayerState],
        victim: PlayerState,
        damage: int,
        now: float,
    ) -> bool:
        """Apply damage to victim; returns True if hit took effect."""
        if self.state != STATE_PLAYING:
            return False
        if not victim.alive:
            return False
        if now < victim.invuln_until:
            return False

        dmg = int(clamp(damage, 1, 8))
        victim.petals = max(0, victim.petals - dmg)
        victim.hit_flash_until = now + 0.35

        hit_pos = [victim.head_pos[0], max(0.7, victim.head_pos[1] - 0.32), victim.head_pos[2]]
        attacker_team = attacker.team if attacker is not None else (1 - victim.team)

        if victim.petals <= 0:
            victim.alive = False
            victim.respawn_at = now + RESPAWN_DELAY_SEC
            if attacker is not None:
                attacker.ko += 1
            if attacker_team == TEAM_BLUE:
                self.blue_score += 1
            else:
                self.red_score += 1
            self.add_impact(hit_pos, "ko", attacker_team, ttl=0.85)
            atk_name = attacker.name if attacker else ("BLUE" if attacker_team == TEAM_BLUE else "RED")
            side_tag = "BLUE" if attacker_team == TEAM_BLUE else "RED"
            self.push_event(f"{atk_name} K.O. {victim.name}! (+1 {side_tag})", "ko")

            if self.blue_score >= self.rules.win_ko or self.red_score >= self.rules.win_ko:
                self.finish_match()
        else:
            self.add_impact(hit_pos, "hit", attacker_team, ttl=0.45)

        return True

    def finish_match(self) -> None:
        self.state = STATE_SUMMARY
        if self.blue_score > self.red_score:
            self.winner = TEAM_BLUE
            self.push_event(f"MATCH OVER — BLUE WINS {self.blue_score}:{self.red_score}!", "match")
        elif self.red_score > self.blue_score:
            self.winner = TEAM_RED
            self.push_event(f"MATCH OVER — RED WINS {self.red_score}:{self.blue_score}!", "match")
        else:
            self.winner = -1
            self.push_event(f"MATCH OVER — DRAW {self.blue_score}:{self.red_score}!", "match")

    def spawn_demo_bot(self, now: float, team: Optional[int] = None) -> Optional[PlayerState]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        blue, red = self.team_counts()
        chosen_team = team if team in (TEAM_BLUE, TEAM_RED) else (TEAM_BLUE if blue <= red else TEAM_RED)
        if self.find_free_slot(chosen_team) is None:
            chosen_team = 1 - chosen_team
            if self.find_free_slot(chosen_team) is None:
                return None

        idx = self._bot_counter
        self._bot_counter += 1
        cid = f"bot{self.code[-2:]}{idx:03d}"[:8]
        while cid in self.players:
            idx += 1
            cid = f"b{random.randint(1000000, 9999999)}"[:8]
        device = "PICO" if chosen_team == TEAM_BLUE else "PC"
        side_name = "BLUE" if chosen_team == TEAM_BLUE else "RED"
        name = f"DEMO-{side_name}-{idx}"
        return self.add_or_update_player(cid, name, device, chosen_team, None, now, is_bot=True)

    def clear_demo_bots(self) -> int:
        bot_ids = [cid for cid, p in self.players.items() if p.is_bot]
        for cid in bot_ids:
            self.players.pop(cid, None)
        if bot_ids:
            self.push_event(f"Cleared {len(bot_ids)} demo bot(s)", "info")
        return len(bot_ids)

    def to_protocol_room_state(self) -> Dict[str, Any]:
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        return {
            "code": self.code,
            "state": self.state,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "players": [p.to_protocol_dict() for p in ordered],
        }

    def to_room_list_entry(self) -> Dict[str, Any]:
        return {
            "code": self.code,
            "count": len(self.players),
            "max": MAX_PLAYERS_PER_ROOM,
            "state": self.state,
            "maxPetals": self.rules.max_petals,
            "duration": self.rules.duration,
        }

    def to_spectator_state(
        self,
        now: float,
        fpv_meta_fn: Optional[Callable[[str, float], Tuple[bool, float]]] = None,
    ) -> Dict[str, Any]:
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        players_out = []
        for p in ordered:
            has_fpv, fpv_ms = fpv_meta_fn(p.client_id, now) if fpv_meta_fn is not None else (False, 0.0)
            players_out.append(
                p.to_spectator_dict(now, self.rules.max_petals, has_fpv=has_fpv, fpv_updated_ms=fpv_ms)
            )
        return {
            "code": self.code,
            "state": self.state,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "serverTime": round(time.time(), 3),
            "players": players_out,
            "orbs": [o.to_dict() for o in self.orbs],
            "impacts": [e.to_dict() for e in self.impacts],
            "events": list(self.events),
        }

    def to_beacon_csv_item(self) -> str:
        return f"{self.code}:{len(self.players)}:{MAX_PLAYERS_PER_ROOM}:{self.rules.max_petals}:{self.rules.duration}:{self.state}"
