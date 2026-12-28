#!/bin/bash
set -eu
cd "$(dirname "$0")/.."
"$J/bin/javac" -d build/test src/{Court,BoxFix,BoxTrack,PlainBox,Measure,CornerMeasure}.java tests/*.java
for c in PlainCheck BoxCheck CourtCheck MeasureCheck CornerCheck EdgeCheck TrackCheck; do "$J/bin/java" -Djava.awt.headless=true -cp build/test org.picoarena.camera.$c; done
