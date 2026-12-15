# Older-nightly CSV fixture

Mechanically derived from the header and emitted-property order of the serializer
at commit 05b418e9 (2023-03-11), with all save filters enabled. Synthetic field
values come from legacy-export-964d7c2.csv. This is not a captured user export and
the historical app was not executed. No real credentials are present.

The redirect headers are separate. The inheritance tail lists UserViaAPI, audio
capture, and RDP version while emitting audio capture, RDP version, and UserViaAPI.
The synthetic flags are true, false, true in emitted order.

Historical source SHA-256: 251aff6ee2e94429c539fcac1ac84b1782a032a0339527f4600ad88fcb9a42b1
