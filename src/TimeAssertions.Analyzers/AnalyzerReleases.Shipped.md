## Release 0.13.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
TIMEA001 | TimeAssertions | Info | Real-time wait in test code
TIMEA002 | TimeAssertions | Warning | Real-time wait in a method that moves a fake clock
TIMEA003 | TimeAssertions | Info | Wall-clock read in test code
TIMEA004 | TimeAssertions | Warning | Fake clock moved inside a poll
TIMEA005 | TimeAssertions | Info | Stopwatch duration asserted
TIMEA006 | TimeAssertions | Disabled | TimeProvider.System in a unit test
