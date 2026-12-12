use std::path::Path;
use std::process::Command;

// A synthetic replay, without real players. A controller reports 0 and then 321.
// Between these updates an untracked entity sends both a high-bit fixed8 enum
// and a length-prefixed CUtlBinaryBlock. The following update must stay aligned.
#[test]
fn reads_damage_after_skipping_new_wire_encodings() {
    let fixture = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("tests/fixtures/hero_damage_fixed8.dem");
    let result = Command::new(env!("CARGO_BIN_EXE_ThreatHudBroadcastParser"))
        .arg("--check-demo")
        .arg(fixture)
        .output()
        .expect("start offline replay check");
    assert!(
        result.status.success(),
        "{}",
        String::from_utf8_lossy(&result.stderr)
    );
    let summary = String::from_utf8(result.stdout).unwrap();
    let fields: Vec<_> = summary.trim().split(" | ").collect();
    for expected in ["REPLAY OK", "samples=2", "players=1", "maxHeroDamage=321"] {
        assert!(fields.contains(&expected), "{summary}");
    }
}
