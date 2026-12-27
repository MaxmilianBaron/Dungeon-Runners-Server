use super::*;
const START: &str = "[HEALTH-TICK] tick=0 entity=9 rng=1 hp=256\n";
const HIT: &str = "[HEALTH-TICK] tick=1 entity=9 rng=2 hp=0\n";
const HEAL: &str = "[HEALTH-TICK] tick=2 entity=9 rng=3 hp=256\n";
fn trace(a: &str, b: &str) -> Result<Report> {
    compare(a.as_bytes(), b.as_bytes(), 9)
}

#[test]
fn rollover_and_conflicts() {
    let server = "boot\n[HEALTH-TICK] tick=30 entity=8 rng=18 hp=0\n[HEALTH-TICK] tick=30 entity=9 rng=625 hp=256\n[HEALTH-TICK] tick=31 entity=9 rng=627 hp=0\n";
    assert!(
        trace(server, "31 1 256 50 70\r\n32 3 0")
            .unwrap()
            .complete()
    );
    assert_eq!(
        trace(server, "31 2 256\n32 3 1\n34 4 0").unwrap(),
        Report {
            compared: 2,
            missing: 1,
            rng: 1,
            hp: 1,
            first_rng: 31,
            first_hp: 32,
            client_hp: 1,
            first_server_gap: 34,
            both: 1,
            ..Default::default()
        }
    );
    assert_eq!(
        trace(server, "31 1 256\n31 1 256").unwrap(),
        Report {
            compared: 1,
            missing_client: 1,
            first_client_gap: 32,
            ..Default::default()
        }
    );
    assert_eq!(
        trace(server, "31 1 256\n31 1 255\n31 1 254\n31 1 256\n32 3 1").unwrap(),
        Report {
            compared: 2,
            conflicts: 1,
            first_conflict: 31,
            hp: 2,
            first_hp: 31,
            server_hp: 256,
            client_hp: 255,
            ..Default::default()
        }
    );
    for bad in ["30 1 256", "31 -1 256", "31 1 256\n30 1 256"] {
        assert!(trace(server, bad).is_err())
    }
}

#[test]
fn coverage() {
    let full = [START, HIT, HEAL].concat();
    let sparse = "1 1 256\n3 3 256";
    for (server, client, want) in [
        (
            full.as_str(),
            sparse,
            Report {
                compared: 2,
                missing_client: 1,
                first_client_gap: 2,
                ..Default::default()
            },
        ),
        (
            &[START, HEAL].concat(),
            sparse,
            Report {
                compared: 2,
                both: 1,
                ..Default::default()
            },
        ),
        (
            &full,
            "2 2 0",
            Report {
                compared: 1,
                missing_client: 2,
                first_client_gap: 1,
                ..Default::default()
            },
        ),
        (
            START,
            "1 1 255",
            Report {
                compared: 1,
                hp: 1,
                first_hp: 1,
                server_hp: 256,
                client_hp: 255,
                ..Default::default()
            },
        ),
    ] {
        let r = trace(server, client).unwrap();
        assert_eq!(r, want);
        assert!(!r.complete());
    }
    assert!(
        trace(&[START, HIT].concat(), "1 1 256\n1 1 256\n2 2 0")
            .unwrap()
            .complete()
    );
}

#[test]
fn invalid() {
    for bad in [
        "1 1 256.5",
        "1 1 +256",
        "0 1 256",
        "1 1 4294967296",
        "1 1",
        "",
    ] {
        assert!(trace(START, bad).is_err())
    }
    for bad in [
        START.replace("256", "256x"),
        START.repeat(2),
        START.replace("tick=0", "tick=4294967295"),
    ] {
        assert!(trace(&bad, "1 1 256").is_err())
    }
}

#[test]
fn every_wire_unit_matters() {
    for hp in [0, 1, 255, 256, u32::MAX - 1, u32::MAX] {
        let server = START.replace("256", &hp.to_string());
        for delta in [0, 1, 256] {
            let r = trace(&server, &format!("1 625 {}", hp ^ delta)).unwrap();
            assert_eq!(r.complete(), delta == 0);
        }
    }
}

#[test]
fn signed_position_and_context() {
    let source = START.replace("hp=256", "hp=256 xy=-17,33 room=100");
    let r = trace(&source, "1 1 256 -17 32").unwrap();
    assert_eq!((r.position, r.first_position, r.compared_xy), (1, 1, 1));
    assert!(!r.complete());
    assert!(trace(&source, "1 1 256 -17 33").unwrap().complete());
    assert!(trace(&source, "1 1 256 -17").is_err());
}
