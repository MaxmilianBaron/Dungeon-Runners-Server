use std::{env, fs, path::Path};
fn visit(dir: &Path, hash: &mut u64) {
    println!("cargo:rerun-if-changed={}", dir.display());
    if dir.is_dir() {
        let mut files = fs::read_dir(dir)
            .unwrap()
            .map(|e| e.unwrap().path())
            .collect::<Vec<_>>();
        files.sort();
        for p in files {
            visit(&p, hash)
        }
    } else {
        for b in fs::read(dir).unwrap() {
            *hash = (*hash ^ u64::from(b)).wrapping_mul(1099511628211)
        }
    }
}
fn main() {
    let mut hash = 14695981039346656037;
    for path in [
        "build.rs",
        "Cargo.lock",
        "Cargo.toml",
        "src",
        "../DungeonRunnersServer/Native",
    ] {
        visit(Path::new(path), &mut hash);
    }
    println!("cargo:rustc-env=DR_SOURCE={hash:016x}");
    println!("cargo:rustc-env=DR_TARGET={}", env::var("TARGET").unwrap());
}
