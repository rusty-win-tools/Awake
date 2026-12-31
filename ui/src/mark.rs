type Segment = (i16, i16, i16, i16);

pub(super) fn design(_name: &str) -> ([u8; 3], &'static [Segment]) {
    let color = [255, 186, 110];
    let lines: &[Segment] = &[
        (12, 25, 45, 25),
        (45, 25, 45, 38),
        (45, 38, 42, 44),
        (42, 44, 36, 47),
        (36, 47, 21, 47),
        (21, 47, 15, 44),
        (15, 44, 12, 38),
        (12, 38, 12, 25),
        (45, 28, 52, 28),
        (52, 28, 55, 32),
        (55, 32, 53, 37),
        (53, 37, 45, 38),
        (10, 53, 48, 53),
        (22, 9, 19, 13),
        (19, 13, 22, 18),
        (34, 9, 31, 13),
        (31, 13, 34, 18),
    ];
    (color, lines)
}

pub fn pixels(name: &str) -> Vec<u8> {
    let (color, lines) = design(name);
    let mut pixels = Vec::with_capacity(64 * 64 * 4);
    for y in 0..64 {
        for x in 0..64 {
            let (x, y) = (x as f32, y as f32);
            let outside = (x - x.clamp(14., 49.)).hypot(y - y.clamp(14., 49.)) > 14.;
            let distance = lines
                .iter()
                .map(|&(x1, y1, x2, y2)| {
                    let (a, b) = (x - x1 as f32, y - y1 as f32);
                    let (dx, dy) = ((x2 - x1) as f32, (y2 - y1) as f32);
                    let p = ((a * dx + b * dy) / (dx * dx + dy * dy)).clamp(0., 1.);
                    (a - dx * p).hypot(b - dy * p)
                })
                .fold(64., f32::min);
            let coverage = (2.65 - distance).clamp(0., 1.);
            for (bg, fg) in [17u8, 26, 40].iter().zip(color) {
                pixels.push((*bg as f32 * (1. - coverage) + fg as f32 * coverage) as u8);
            }
            pixels.push(if outside { 0 } else { 255 });
        }
    }
    pixels
}
