#!/usr/bin/env bash
# Run Better Hotkeys in-game test specs (mod/BetterHotkeys.Tests/specs/*.json) in Dawn of War IV.
#
#   tools/run_tests.sh [--keep] [spec-name-or-path ...]   run the specs (none given: all) in ONE mission
#   tools/run_tests.sh --stop                             quit the harness game and restore everything
#
# All the given specs run as one batch in one mission (each spec spawns its own units at its own spot).
# --keep leaves the game running in the harness's idle state afterwards: the next call reuses it (a new run
# request starts a fresh mission without restarting the game). A rebuilt BetterHotkeys.dll or test plugin doesn't
# need a relaunch either: the harness game runs them through the test host (mod/BetterHotkeys.TestHost, never
# shipped), which unloads the old builds and loads the new ones in the running game. Only a changed test host
# itself means quitting and relaunching.
#
# The player's Better Hotkeys folder (profile.json, cards.json) is never written by tests: while a batch runs, the
# mod uses BetterHotkeys.Tests/profile; when the harness is idle, the left-running game is the player's again (their
# profile, and editor changes saved to it). A session (first launch .. game closed) keeps a dated copy of that
# folder in ~/.cache/bh_tests_backups (the last 10) and never restores it over the player's later edits. It backs
# up the cfg and LogOutput.log and restores them when it ends; config.dat is checksummed. For a launch, only the
# test host is in BepInEx/plugins (BetterHotkeys.dll is taken out so BepInEx doesn't load the mod itself); the
# builds go to BepInEx/config/BetterHotkeys.Tests/host/. Once the game has loaded the host, the host leaves
# BepInEx/plugins and the latest BetterHotkeys.dll goes back there.
# Results: mod/BetterHotkeys.Tests/results/<time>/ (summary.txt, results.json, LogOutput.log).
# The game sometimes crashes while loading the arena, before any test runs: when it exits by itself in a phase
# before Tests, the same request is relaunched (LOAD_RETRIES, default 2; the crashed log is kept as
# LogOutput-crash<n>.log). A crash during the tests is reported, never retried.
#
# Safety: a DawnOfWar4.exe without a live harness heartbeat is the player's game: the script refuses to run,
# touches nothing, kills nothing. It only kills game processes it launched itself (recorded in the session).
set -uo pipefail

REPO="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4}"
BEP="$GAME/BepInEx"
PLUGINS="$BEP/plugins"
TESTDIR="$BEP/config/BetterHotkeys.Tests"
MODCFG_DIR="$BEP/config/BetterHotkeys"
MODCFG="$BEP/config/dow4.betterhotkeys.cfg"
CONFIG_DAT="$GAME/../Config/config.dat"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
APPID=2272360
TIMEOUT="${RUN_TIMEOUT:-1500}"   # per batch, seconds, launch included
LOAD_RETRIES="${LOAD_RETRIES:-2}" # relaunches when the game dies before the tests start (it sometimes crashes loading the arena)
SPECS_DIR="$REPO/mod/BetterHotkeys.Tests/specs"
OUT_ROOT="$REPO/mod/BetterHotkeys.Tests/results"
SESSION="${XDG_CACHE_HOME:-$HOME/.cache}/bh_tests_session"
MOD_DLL="$REPO/mod/BetterHotkeys/bin/Release/net6.0/BetterHotkeys.dll"
TEST_DLL="$REPO/mod/BetterHotkeys.Tests/bin/Release/net6.0/BetterHotkeys.Tests.dll"
HOST_DLL="$REPO/mod/BetterHotkeys.TestHost/bin/Release/net6.0/BetterHotkeys.TestHost.dll"
HOSTDIR="$TESTDIR/host"

die() { echo "run_tests: $*" >&2; exit 2; }
sum() { [ -e "$1" ] && sha256sum "$1" | cut -d' ' -f1 || echo absent; }

# Game processes (the exe under Proton and its Steam/Proton wrappers), not shells whose command line mentions it.
game_pids() {
    local p
    for p in $(pgrep -f 'DawnOfWar4\.exe'); do
        case "$(cat /proc/$p/comm 2>/dev/null)" in bash|sh|dash|zsh|grep|pgrep|timeout|tail|sed|"") continue ;; esac
        echo "$p"
    done
}

# The harness heartbeat (status.json, rewritten every 2 s by the test plugin):
# "<age seconds> <testDll> <modDll> <phase> <hostDll or ->".
heartbeat() {
    python3 -I - "$TESTDIR/status.json" <<'EOF'
import json, sys, time
try:
    s = json.load(open(sys.argv[1]))
    print(int(time.time() - s["time"]), s.get("testDll"), s.get("modDll"), s.get("phase"), s.get("hostDll") or "-")
except Exception:
    print("9999 - - - -")
EOF
}
harness_alive() { [ "$(heartbeat | cut -d' ' -f1)" -lt 15 ] 2>/dev/null; }

session_start() {
    mkdir -p "$SESSION"
    if [ -d "$MODCFG_DIR" ]; then
        local keep="${XDG_CACHE_HOME:-$HOME/.cache}/bh_tests_backups"
        mkdir -p "$keep" && tar -C "$BEP/config" -cf "$keep/$(date +%Y%m%d-%H%M%S).tar" BetterHotkeys
        ls -1t "$keep"/*.tar 2>/dev/null | tail -n +11 | xargs -r rm -f
    fi
    [ -f "$MODCFG" ] && cp -p "$MODCFG" "$SESSION/cfg"
    [ -f "$BEP/LogOutput.log" ] && cp -p "$BEP/LogOutput.log" "$SESSION/LogOutput.log"
    {
        echo "CONFIG_DAT_SUM=$(sum "$CONFIG_DAT")"
        echo "PROFILE_SUM=$(sum "$MODCFG_DIR/profile.json")"
        echo "CFG_SUM=$(sum "$MODCFG")"
    } > "$SESSION/sums"
    : > "$SESSION/pids"
}

# End of a session: our game must be gone. Restores the player's files and checks them.
session_end() {
    [ -d "$SESSION" ] || return 0
    rm -f "$PLUGINS/BetterHotkeys.Tests.dll" "$PLUGINS/BetterHotkeys.TestHost.dll"
    [ -f "$PLUGINS/BetterHotkeys.dll" ] || cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
    rm -rf "$TESTDIR"
    [ -f "$SESSION/cfg" ] && cp -p "$SESSION/cfg" "$MODCFG"
    [ -f "$SESSION/LogOutput.log" ] && cp -p "$SESSION/LogOutput.log" "$BEP/LogOutput.log"
    # shellcheck disable=SC1091
    . "$SESSION/sums"
    local bad=0
    [ "$(sum "$CONFIG_DAT")" = "$CONFIG_DAT_SUM" ] || { echo "run_tests: ERROR config.dat changed!" >&2; bad=1; }
    # Tests never write the player's profile: a change is theirs (edited in the left-running game), kept.
    [ "$(sum "$MODCFG_DIR/profile.json")" = "$PROFILE_SUM" ] || echo "== profile.json changed during the session (editor changes): kept. Copy from the session start in ~/.cache/bh_tests_backups."
    [ "$(sum "$MODCFG")" = "$CFG_SUM" ] || { echo "run_tests: ERROR cfg differs after restore" >&2; bad=1; }
    rm -rf "$SESSION"
    [ $bad -eq 0 ] && echo "== Session ended: game closed, test plugin removed, cfg and log restored, profile kept, config.dat unchanged."
    return $bad
}

# Stop our harness game: a quit request, then (only our recorded pids) kill.
stop_our_game() {
    if harness_alive; then
        printf '{"Id":"quit-%s","Quit":true}\n' "$(date +%s%N)" > "$TESTDIR/run.json.tmp" && mv "$TESTDIR/run.json.tmp" "$TESTDIR/run.json"
        for _ in $(seq 1 30); do [ -z "$(game_pids)" ] && break; sleep 2; done
    fi
    local p
    for p in $(cat "$SESSION/pids" 2>/dev/null); do kill -0 "$p" 2>/dev/null && { echo "run_tests: stopping our game process $p"; kill "$p"; }; done
    for _ in $(seq 1 15); do [ -z "$(game_pids)" ] && break; sleep 2; done
    for p in $(cat "$SESSION/pids" 2>/dev/null); do kill -0 "$p" 2>/dev/null && kill -9 "$p"; done
    sleep 2
}

# The builds the test host loads; a new generation id makes a running host swap them in.
stage_builds() {
    mkdir -p "$HOSTDIR"
    local f
    for f in "$MOD_DLL" "$TEST_DLL" "${MOD_DLL%.dll}.pdb" "${TEST_DLL%.dll}.pdb"; do
        [ -f "$f" ] && cp "$f" "$HOSTDIR/$(basename "$f").tmp" && mv "$HOSTDIR/$(basename "$f").tmp" "$HOSTDIR/$(basename "$f")"
    done
    date +%s%N > "$HOSTDIR/generation.tmp" && mv "$HOSTDIR/generation.tmp" "$HOSTDIR/generation"
}

# A launch: only the test host in BepInEx/plugins.
install_host() {
    rm -f "$PLUGINS/BetterHotkeys.dll" "$PLUGINS/BetterHotkeys.Tests.dll"
    cp "$HOST_DLL" "$PLUGINS/BetterHotkeys.TestHost.dll"
}

# The game has loaded the host: plugins back to the player's set (with the latest mod build).
uninstall_host() {
    rm -f "$PLUGINS/BetterHotkeys.TestHost.dll"
    cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
}

[ -d "$BEP" ] || die "BepInEx not found in $GAME"
[ -f "$CONFIG_DAT" ] || die "config.dat not found at $CONFIG_DAT"

# --- what is running? ---
running="$(game_pids)"
ours=0
if [ -n "$running" ]; then
    if [ -d "$SESSION" ] && harness_alive; then ours=1
    else die "Dawn of War IV is running (pid $(echo $running)) without the test harness: that is the player's game. Not touching anything."; fi
elif [ -d "$SESSION" ]; then
    echo "run_tests: a previous session wasn't closed (game gone): restoring it first."
    session_end || exit 2
fi

if [ "${1:-}" = "--stop" ]; then
    [ $ours -eq 1 ] && stop_our_game
    [ -n "$(game_pids)" ] && die "game still running; session left open"
    session_end; exit $?
fi
KEEP=0
if [ "${1:-}" = "--keep" ]; then KEEP=1; shift; fi

# --- specs ---
specs=()
if [ $# -eq 0 ]; then
    for f in "$SPECS_DIR"/*.json; do specs+=("$f"); done
else
    for a in "$@"; do
        if [ -f "$a" ]; then specs+=("$(cd "$(dirname "$a")" && pwd)/$(basename "$a")")
        elif [ -f "$SPECS_DIR/$a.json" ]; then specs+=("$SPECS_DIR/$a.json")
        else die "no spec '$a'"; fi
    done
fi
[ ${#specs[@]} -gt 0 ] || die "no specs"

echo "== Building"
log="$(mktemp)"
for proj in BetterHotkeys.Tests/BetterHotkeys.Tests.csproj BetterHotkeys.TestHost/BetterHotkeys.TestHost.csproj; do
    "$DOTNET" build -c Release "$REPO/mod/$proj" -v q -nologo >"$log" 2>&1 \
        || { cat "$log"; rm -f "$log"; die "build failed ($proj)"; }
done
rm -f "$log"
[ -f "$MOD_DLL" ] && [ -f "$TEST_DLL" ] && [ -f "$HOST_DLL" ] || die "build outputs missing"

# --- reuse our game, or (re)launch ---
if [ $ours -eq 1 ]; then
    read -r _ hb_test hb_mod hb_phase hb_host <<<"$(heartbeat)"
    if [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; then
        echo "== Reusing the running harness game (same dlls)"
    elif [ "$hb_host" = "$(sum "$HOST_DLL")" ] && [ "$hb_phase" = Idle ]; then
        echo "== New builds: the test host swaps them into the running game"
        stage_builds
        t0=$(date +%s)
        until read -r _ hb_test hb_mod _ _ <<<"$(heartbeat)"; [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; do
            [ $(( $(date +%s) - t0 )) -lt 60 ] || break
            [ -z "$(game_pids)" ] && break
            sleep 1
        done
        if [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; then
            echo "   reloaded in $(( $(date +%s) - t0 )) s"
            cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
        else
            echo "== The host didn't load the new builds within 60 s: quitting the game to relaunch"
            stop_our_game
            [ -n "$(game_pids)" ] && die "couldn't stop our game"
            ours=0
        fi
    else
        echo "== Can't reload into the running game (phase $hb_phase, its host ${hb_host:0:12}, built host $(sum "$HOST_DLL" | cut -c1-12)): quitting it to relaunch"
        stop_our_game
        [ -n "$(game_pids)" ] && die "couldn't stop our game"
        ours=0
    fi
fi
launched=0
if [ $ours -eq 0 ]; then
    [ -d "$SESSION" ] || session_start
    rm -rf "$TESTDIR"; mkdir -p "$TESTDIR"
    stage_builds
    install_host
    launched=1
fi

id="$(date +%Y%m%d-%H%M%S)"
write_request() {
python3 -I - "$TESTDIR/run.json" "$id" "$KEEP" "${specs[@]}" <<'EOF'
import json, sys, os
out, rid, keep, specs = sys.argv[1], sys.argv[2], sys.argv[3] == "1", sys.argv[4:]
tests = [json.load(open(p)) for p in specs]
# "order" (default 50) then name: tests that change slot-wide state (e.g. the Noosphere level) go last.
tests.sort(key=lambda t: (t.get("order", 50), t.get("name", "")))
tmp = out + ".tmp"
with open(tmp, "w") as f:
    json.dump({"Id": rid, "KeepAlive": keep, "Tests": tests}, f, indent=1)
os.replace(tmp, out)
EOF
}
write_request
PLAYER_PROFILE_BEFORE="$(sum "$MODCFG_DIR/profile.json")"
echo "== Request $id: $(for s in "${specs[@]}"; do basename "$s" .json; done | tr '\n' ' ')"

launch_game() {
    echo "   launching Dawn of War IV through Steam (it takes over the screen)..."
    steam -applaunch "$APPID" >/dev/null 2>&1 &
    local t0; t0=$(date +%s)
    while [ -z "$(game_pids)" ] && [ $(( $(date +%s) - t0 )) -lt 180 ]; do sleep 2; done
    pids="$(game_pids | tr '\n' ' ')"
    [ -n "$pids" ] || { session_end; die "the game didn't start within 180 s"; }
    echo "$pids" > "$SESSION/pids"
    echo "   game running (pid $pids)"
}

out="$OUT_ROOT/$id"
mkdir -p "$out"
start=$(date +%s)
[ $launched -eq 1 ] && launch_game

crashes=0
while :; do
    status=timeout
    removed=0
    while [ $(( $(date +%s) - start )) -lt "$TIMEOUT" ]; do
        # Once the harness runs, the host is loaded: plugins back to the player's set at once.
        if [ $removed -eq 0 ] && harness_alive; then uninstall_host; removed=1; fi
        if [ -f "$TESTDIR/summary-$id.txt" ]; then status=done; break; fi
        [ -z "$(game_pids)" ] && { status=exited; break; }
        sleep 3
    done
    [ "$status" = exited ] || break
    # The game closed by itself. Before the Tests phase that's the arena-load crash: relaunch the same request.
    phase="$(heartbeat | cut -d' ' -f4)"
    case "$phase" in Idle|Menu|ToMenu|Starting|Loading|Settle|-) ;; *) break ;; esac
    [ $crashes -lt "$LOAD_RETRIES" ] || break
    crashes=$((crashes + 1))
    cp "$BEP/LogOutput.log" "$out/LogOutput-crash$crashes.log" 2>/dev/null
    echo "   the game closed during $phase, before any test ran (crash $crashes of at most $LOAD_RETRIES): relaunching"
    install_host
    rm -f "$TESTDIR/status.json"
    write_request
    launch_game
done

cp "$TESTDIR/results-$id.json" "$out/results.json" 2>/dev/null
cp "$TESTDIR/summary-$id.txt" "$out/summary.txt" 2>/dev/null
for f in "$TESTDIR"/shot-*.png; do [ -f "$f" ] && mv "$f" "$out/"; done
cp "$BEP/LogOutput.log" "$out/LogOutput.log" 2>/dev/null
rc=0
if [ -f "$out/summary.txt" ]; then
    cat "$out/summary.txt"
    head -1 "$out/summary.txt" | grep -q '^PASSED' || rc=1
else
    echo "   no results ($status). Log tail:"; tail -25 "$out/LogOutput.log" 2>/dev/null | sed 's/^/   /'
    rc=1
fi
launches=$(( launched + crashes ))
grep -q "Patches applied more than once" "$out/LogOutput.log" 2>/dev/null && echo "   WARNING: an old build's Harmony patches survived a reload (see the log)"
[ "$(sum "$MODCFG_DIR/profile.json")" = "$PLAYER_PROFILE_BEFORE" ] ||
    echo "== WARNING: the player's profile.json changed during this batch (tests must use BetterHotkeys.Tests/profile)."
echo "   results: $out ($(( $(date +%s) - start )) s, $([ $launches -gt 0 ] && echo "$launches launch(es)$([ $crashes -gt 0 ] && echo ", $crashes load crash(es) retried")" || echo "no launch: reused the game"))"

if [ $KEEP -eq 1 ] && [ "$status" = done ] && [ -n "$(game_pids)" ]; then
    echo "== Game left running (harness idle). Next: tools/run_tests.sh [--keep] ...; finish with tools/run_tests.sh --stop"
    exit $rc
fi
stop_our_game
[ -n "$(game_pids)" ] && { echo "run_tests: game still running; session left open" >&2; exit 2; }
session_end || rc=2
exit $rc
