#!/bin/sh
# Runs a suite in the test runner: unit (unit and integration tests), e2e, or all.
#   ./run-tests.sh [--repeat N] [suite] [xUnit options]
# --repeat runs it N times in a row, stopping at the first failure. xUnit options narrow it, for example
#   ./run-tests.sh --repeat 20 unit -class '*RegistrationTests'
# Tests marked Requires=host or Requires=gpu run only with SOUNDING_TESTS_HOST=1 or SOUNDING_TESTS_GPU=1.
set -eu

repeat=1
if [ "${1:-}" = "--repeat" ]; then
    repeat=$2
    shift 2
fi
suite=${1:-all}
[ "$#" -eq 0 ] || shift

[ "${SOUNDING_TESTS_HOST:-}" = 1 ] || set -- "$@" -trait- Requires=host
[ "${SOUNDING_TESTS_GPU:-}" = 1 ] || set -- "$@" -trait- Requires=gpu

dotnet_tests() {
    mkdir -p test-results
    for project in tests/*/*.csproj; do
        name=$(basename "$project" .csproj)
        "$(dirname "$project")/bin/Release/net11.0/$name" -noColor -result-trx "test-results/$name.trx" "$@"
    done
}

e2e_tests() {
    echo "There are no E2E tests yet." >&2
    return 1
}

run=1
while [ "$run" -le "$repeat" ]; do
    [ "$repeat" -eq 1 ] || echo "Run $run of $repeat"
    case "$suite" in
        unit) dotnet_tests "$@" ;;
        e2e) e2e_tests ;;
        all)
            dotnet_tests "$@"
            if [ -d tests/e2e ]; then e2e_tests; fi
            ;;
        *) echo "Unknown suite '$suite': unit, e2e or all." >&2; exit 2 ;;
    esac
    run=$((run + 1))
done
