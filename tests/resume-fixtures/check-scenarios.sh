#!/bin/zsh
set -euo pipefail
root="$PWD/work/downloader/tests"
fixture="$root/resume-fixtures"
verification="$root/Resume Final Check.app/Contents/MacOS/YouTubeDownloader"
ffmpeg_bin="$PWD/work/downloader/tools/lgpl/ffmpeg"
run() {
    mkdir -p "$root/$1"
    NO_PROXY='localhost,127.0.0.1' no_proxy='localhost,127.0.0.1' \
        DOWNLOADER_TEST_INFO_JSON="$fixture/info.json" DOWNLOADER_TEST_DIRECTORY="$root/$1" \
        DOWNLOADER_TEST_URL='https://youtu.be/aqz-KE-bpKQ' DOWNLOADER_TEST_SCENARIO="$2" "$verification"
}
printf 'slow\n' > "$fixture/mode"
run resume-final-quit quit
printf 'normal\n' > "$fixture/mode"
run resume-final-quit restore
printf 'slow\n' > "$fixture/mode"
run resume-final-reject quit
printf 'reject\n' > "$fixture/mode"
run resume-final-reject reject-resume
printf 'normal\n' > "$fixture/mode"
run resume-final-reject start-over
printf 'slow\n' > "$fixture/mode"
run resume-final-discard quit
run resume-final-discard discard
printf 'normal\n' > "$fixture/mode"
for mode in quit reject; do
    movie=("$root/resume-final-$mode"/*.mp4)
    [[ ${#movie[@]} == 1 ]]
    "$ffmpeg_bin" -v error -xerror -i "$movie[1]" -map 0:v:0 -map 0:a:0 -f null -
    print "Verified one readable file with audio and video after $mode"
done
