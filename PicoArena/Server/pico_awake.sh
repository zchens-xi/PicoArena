#!/system/bin/sh
# Runs as the authorized adb shell. No boot service or persistent system property.
# Use only the temporary PICO property, never change the proximity sensor.
set -u
umask 077
cd "$(dirname "$0")" || exit 1
pkg=com.picoarena.phasebreak
key=pvr.factorytest.never.sleep
state=session

running() {
    [ -f "$state/pid" ] || return 1
    read -r owner < "$state/pid" || return 1
    case "$owner" in ''|*[!0-9]*) return 1;; esac
    kill -0 "$owner" 2>/dev/null && grep -q 'pico_awake.sh' "/proc/$owner/cmdline"
}

restore() {
    [ -f "$state/changed" ] || return 0
    # We only change a previously disabled setting, and never clear a pre-existing 1.
    if [ "$(getprop "$key")" = 1 ]; then
        setprop "$key" 0 && [ "$(getprop "$key")" = 0 ] || return 1
    fi
    rm -f "$state/changed"
}

cleanup() {
    restore || { echo "RESTORE_FAILED"; rm -f "$state/pid"; return 1; }
    rm -f "$state/pid" "$state/stop" "$state/ready" "$state/armed"
    rmdir "$state" 2>/dev/null || :
}

foreground() {
    # Input focus may pass to the PICO overlay without changing the resumed app.
    top=$(dumpsys activity activities 2>/dev/null | grep -E 'mResumedActivity|topResumedActivity|ResumedActivity:|Resumed: ' | head -n 1)
    if [ -z "$top" ]; then
        top=$(dumpsys window windows 2>/dev/null | grep -E 'mCurrentFocus=|mFocusedApp=' | head -n 1)
    fi
    case "$top" in *"$pkg/"*) return 0;; *) return 1;; esac
}

case "${1:-status}" in
    watch)
        echo "$$" > "$state/pid" || exit 1
        trap 'cleanup' EXIT
        trap 'exit 0' INT TERM
        missed=0
        while [ ! -f "$state/stop" ]; do
            game=$(pidof "$pkg" 2>/dev/null)
            if [ ! -f "$state/armed" ] && [ "$game" != "$2" ]; then break; fi
            if [ -z "$game" ]; then
                if [ -f "$state/ready" ]; then
                    restore || exit 1
                    rm -f "$state/ready"
                fi
                sleep 2
                continue
            fi
            if foreground; then
                missed=0
                case "$(getprop "$key")" in
                    1) ;;
                    0|'')
                        : > "$state/changed" || exit 1
                        setprop "$key" 1 && [ "$(getprop "$key")" = 1 ] || { echo WRITE_DENIED; exit 1; }
                        ;;
                    *) echo UNKNOWN_PROPERTY_VALUE; exit 1;;
                esac
                : > "$state/ready"
            else
                missed=$((missed+1))
                if [ "$missed" -ge 2 ]; then
                    restore || exit 1
                    rm -f "$state/ready"
                fi
            fi
            sleep 3
        done
        ;;
    start|arm)
        [ "$(getprop ro.product.model)" = A8110 ] || { echo UNSUPPORTED_MODEL; exit 1; }
        app=$(pidof "$pkg" 2>/dev/null)
        if [ "$1" = start ] && [ -z "$app" ]; then echo GAME_NOT_RUNNING; exit 1; fi
        if ! running; then
            if [ -d "$state" ]; then
                # Recover after a terminated watchdog, without touching other settings.
                [ -f "$state/pid" ] || [ -f "$state/changed" ] || { echo BUSY_USE_STOP; exit 1; }
                cleanup || exit 1
            fi
            mkdir "$state" || exit 1
            if [ "$1" = arm ]; then : > "$state/armed"; fi
            nohup setsid sh ./pico_awake.sh watch "$app" </dev/null >watch.log 2>&1 &
        elif [ "$1" = arm ]; then
            : > "$state/armed"
        fi
        for n in 1 2 3 4 5 6 7 8; do
            sleep 1
            if [ "$1" = arm ] && running && [ -f "$state/armed" ]; then echo ARMED; exit 0; fi
            if running && [ -f "$state/ready" ] && [ "$(getprop "$key")" = 1 ]; then
                echo ACTIVE
                exit 0
            fi
            running || break
        done
        cat watch.log 2>/dev/null
        echo NOT_ACTIVE
        sh ./pico_awake.sh stop
        exit 1
        ;;
    stop)
        if [ -d "$state" ]; then
            : > "$state/stop"
            for n in 1 2 3 4 5; do running || break; sleep 1; done
            if running; then echo STOP_PENDING; exit 1; fi
            cleanup || exit 1
        fi
        echo "STOPPED value=$(getprop "$key")"
        ;;
    status)
        if running && [ -f "$state/ready" ] && [ "$(getprop "$key")" = 1 ]; then
            echo ACTIVE
        elif running; then echo STANDBY
        elif [ -f "$state/changed" ]; then echo RESTORE_REQUIRED
        else echo STOPPED; fi
        if running && [ -f "$state/armed" ]; then echo ARMED; fi
        echo "value=$(getprop "$key")"
        dumpsys power | grep -E 'mWakefulness=|Display Power: state='
        ;;
    *) exit 2;;
esac
