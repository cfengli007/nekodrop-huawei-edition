// SPDX-License-Identifier: GPL-2.0-only
//! Settings use a 552px content column. Rows reserve space for their
//! trailing control before wrapping; a section owns exactly one surface.
use super::*;

pub const WIDTH: f32 = 552.;
pub const END: f32 = 520.;
pub const GAP: f32 = 12.;

pub fn grid(n: f32) -> f32 {
    (n / 4.).ceil() * 4.
}
pub fn height(cx: &App, text: &str, width: f32) -> f32 {
    grid(module_fields::wrapped_height(cx, text, width, 12.))
}
pub fn note(x: f32, y: f32, width: f32, h: f32, text: String) -> Div {
    at(x, y, width, h)
        .text_size(px(12.))
        .line_height(px(17.))
        .text_color(rgb(SUB))
        .child(text)
}
pub fn rule(x: f32, y: f32) -> Div {
    at(x, y, END - x, 1.).bg(rgb(EDGE)).opacity(0.72)
}
pub fn surface(y: f32, h: f32) -> Div {
    panel(16., y, 520., h, 8., CARD)
}
pub struct Group {
    body: Div,
    pub height: f32,
}
impl Group {
    pub fn new() -> Self {
        Self {
            body: div(),
            height: 0.,
        }
    }
    pub fn title(mut self, title: String) -> Self {
        self.body = self
            .body
            .child(strong(txt(32., 24., 488., title, 14., INK)));
        self.height = 40.;
        self
    }
    pub fn append(&mut self, h: f32, content: impl IntoElement) {
        let body = std::mem::replace(&mut self.body, div());
        self.body = body.child(at(0., self.height, WIDTH, h).child(content));
        self.height += h;
    }
    // The parent and its dependent controls always share their background.
    pub fn row(
        &mut self,
        cx: &App,
        title: String,
        hint: String,
        control: f32,
        nested: bool,
    ) -> f32 {
        let x = if nested { 56. } else { 32. };
        let w = END - x - control - 16.;
        let detail = height(cx, &hint, w);
        let h = if hint.is_empty() { 52. } else { 48. + detail };
        let mut row = div().when(self.height > 40., |d| d.child(rule(x, 0.)));
        let name = txt(
            x,
            if hint.is_empty() { h / 2. } else { 22. },
            w,
            title,
            13.,
            if nested { SUB } else { INK },
        );
        row = row.child(name);
        if !hint.is_empty() {
            row = row.child(note(x, 34., w, detail, hint));
        }
        let middle = self.height + h / 2.;
        self.append(h, row);
        middle
    }
    pub fn child(&mut self, el: impl IntoElement) {
        let d = std::mem::replace(&mut self.body, div());
        self.body = d.child(el);
    }
    pub fn choice(
        &mut self,
        title: String,
        hint: String,
        on: bool,
        disabled: bool,
        id: usize,
        ctx: &mut Context<Ui>,
        select: impl Fn(&mut Ui, &mut Window, &mut Context<Ui>) + 'static,
    ) {
        let detail = height(ctx, &hint, 444.);
        let h = 40. + detail;
        let body = at(24., 0., 504., h)
            .rounded(px(6.))
            .when(on, |d| d.bg(rgb(TINT)))
            .when(!on && !disabled, |d| d.hover(|s| s.bg(rgb(BG))))
            .child(icon(
                20.,
                18.,
                if on { "\u{eccb}" } else { "\u{ecca}" },
                16.,
                if on { TEAL } else { SUB },
            ))
            .child(txt(40., 18., 448., title, 13., INK).when(on, strong))
            .child(note(40., 30., 444., detail, hint));
        if disabled {
            self.append(h + 4., body.opacity(0.62));
        } else {
            self.append(h + 4., press(body, id, ctx, select));
        }
    }
    pub fn place(self, root: Div, top: &mut f32) -> Div {
        let y = *top;
        *top += self.height + GAP;
        root.child(surface(y, self.height))
            .child(at(0., y, WIDTH, self.height).child(self.body))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[::core::prelude::v1::test]
    fn row_extents_round_up_to_the_next_grid_line() {
        for n in [0., 17., 34., 51., 68., 139.] {
            assert!(grid(n) >= n && grid(n) < n + 4.);
            assert_eq!(grid(n) % 4., 0.);
        }
    }
}
