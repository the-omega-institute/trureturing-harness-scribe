//! Decode top-level declaration names from parser events. The recovered
//! table alone can lose the first spelling or the contents of a prior header.
use super::{Event, EventKind, Source};
use std::{collections::HashMap, ops::Range};

pub(super) struct Declaration {
    path: Vec<String>,
    key: Range<usize>,
    end: usize,
}

pub(super) fn declarations(text: &str, events: &[Event]) -> Vec<Declaration> {
    use EventKind::*;
    let source = Source::new(text);
    let mut list: Vec<Declaration> = Vec::new();
    let mut section = Vec::new();
    let mut arrays = HashMap::<_, usize>::new();
    let mut header: Option<usize> = None;
    let mut start = None;
    let mut key = Vec::new();
    let mut depth = 0usize;
    for &event in events {
        let at = event.span().start();
        let kind = event.kind();
        match kind {
            ArrayOpen | InlineTableOpen => depth += 1,
            ArrayClose | InlineTableClose => depth = depth.saturating_sub(1),
            _ if depth > 0 => continue,
            StdTableOpen | ArrayTableOpen => {
                if let Some(i) = header.take() {
                    list[i].end = at;
                }
                start = Some(at);
                section.clear();
            }
            SimpleKey => {
                start.get_or_insert(at);
                if let Some(raw) = source.get(event) {
                    let mut name = String::new();
                    raw.decode_key(&mut name, &mut ());
                    key.push(name);
                }
            }
            StdTableClose | ArrayTableClose | KeyValSep => {
                let Some(begin) = start.take() else {
                    continue;
                };
                if list.len().checked_sub(1) != header {
                    if let Some(prev) = list.last_mut() {
                        prev.end = begin;
                    }
                }
                let mut path = section.clone();
                path.append(&mut key);
                if kind != KeyValSep {
                    if kind == ArrayTableClose {
                        let index = arrays.entry(path.clone()).or_default();
                        if *index > 0 {
                            path.push(format!("[{index}]"));
                        }
                        *index += 1;
                    }
                    section.clone_from(&path);
                    header = Some(list.len());
                }
                list.push(Declaration {
                    path,
                    key: begin..at,
                    end: text.len(),
                });
            }
            _ => {}
        }
    }
    list
}

pub(super) fn original(list: &[Declaration], at: usize) -> Option<(usize, String, Range<usize>)> {
    let index = list.partition_point(|d| d.key.end <= at);
    let current = list.get(index).filter(|d| d.key.contains(&at))?;
    let mut path = current.path.as_slice();
    while !path.is_empty() {
        if let Some(first) = list[..index].iter().find(|d| d.path == path) {
            return Some((
                current.key.start,
                path.join("."),
                first.key.start..first.end,
            ));
        }
        path = path.split_last()?.1;
    }
    None
}
