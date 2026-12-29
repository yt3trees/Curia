// Markdown live preview for the Curia editor page (CodeMirror 6, bundled as window.CM6).
// The document stays plain Markdown; only its appearance changes. Lines that hold the cursor
// show their marks (#, ** ...), other lines hide them, and tables are drawn as tables.
// Adapted from ERPDesign mock/js/mdedit.js.
'use strict';

const CuriaEditor = (() => {
  const C = CM6;
  const post = m => window.chrome.webview.postMessage(m);
  let view = null, docId = 0;

  // ---- Table rendering. Everything is escaped before it is formatted, so raw HTML stays text.
  const esc = s => s.replace(/[&<>"]/g, c => ({'&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;'}[c]));
  const inline = t => t.split(/(`[^`]+`)/).map(seg => /^`[^`]+`$/.test(seg)
    ? '<code>' + esc(seg.slice(1, -1)) + '</code>'
    : esc(seg)
      .replace(/\[([^\]]+)\]\(([^)]+)\)/g, '<span class="cm-lnk" data-url="$2">$1</span>')
      .replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>')
      .replace(/(^|[^*\w])\*([^*\s][^*]*)\*(?!\*)/g, '$1<i>$2</i>')
      .replace(/~~([^~]+)~~/g, '<s>$1</s>')).join('');
  const cells = row => row.trim().replace(/^\|/, '').replace(/(?<!\\)\|$/, '')
    .split(/(?<!\\)\|/).map(c => c.trim().replace(/\\\|/g, '|'));
  function tableHtml(rows){
    const head = cells(rows[0]);
    const align = cells(rows[1]).map(c => /^:-*:$/.test(c) ? 'center' : /-:$/.test(c) ? 'right' : 'left');
    const tr = (tag, row) => '<tr>' + head.map((_, i) =>
      `<${tag} style="text-align:${align[i] || 'left'}">${inline(row[i] || '')}</${tag}>`).join('') + '</tr>';
    return '<table><thead>' + tr('th', head) + '</thead><tbody>' + rows.slice(2).map(r => tr('td', cells(r))).join('') + '</tbody></table>';
  }

  // ---- Widgets
  class Check extends C.WidgetType {
    constructor(on, pos){ super(); this.on = on; this.pos = pos; }
    eq(o){ return o.on === this.on && o.pos === this.pos; }
    toDOM(){
      const s = document.createElement('span');
      s.className = 'cm-chk' + (this.on ? ' on' : '');
      s.dataset.pos = this.pos;
      s.setAttribute('role', 'checkbox');
      s.setAttribute('aria-checked', String(this.on));
      return s;
    }
    ignoreEvent(){ return false; }
  }
  class Mark extends C.WidgetType {
    constructor(cls, text){ super(); this.cls = cls; this.text = text; }
    eq(o){ return o.cls === this.cls; }
    toDOM(){ const s = document.createElement('span'); s.className = this.cls; s.textContent = this.text; return s; }
    ignoreEvent(){ return false; }
  }
  class Table extends C.WidgetType {
    constructor(src){ super(); this.src = src; }
    eq(o){ return o.src === this.src; }
    toDOM(){ const d = document.createElement('div'); d.className = 'cm-tblw'; d.innerHTML = tableHtml(this.src.split('\n')); return d; }
    ignoreEvent(){ return false; }
  }

  // Front matter would otherwise be read as a rule and a heading. Returns its last line number, or 0.
  function frontMatterEnd(doc){
    if(doc.line(1).text.trimEnd() !== '---' || doc.lines < 3 || !doc.line(2).text.includes(':')) return 0;
    for(let n = 2; n <= Math.min(doc.lines, 200); n++) if(doc.line(n).text.trimEnd() === '---') return n;
    return 0;
  }

  // ---- Inline decorations
  function decorate(view){
    const doc = view.state.doc, out = [], tree = C.syntaxTree(view.state), active = new Set();
    if(view.hasFocus) for(const r of view.state.selection.ranges)
      for(let n = doc.lineAt(r.from).number, e = doc.lineAt(r.to).number; n <= e; n++) active.add(n);
    const lineNo = p => doc.lineAt(p).number, isActive = p => active.has(lineNo(p));
    const space = p => doc.sliceString(p, p + 1) === ' ' ? 1 : 0;
    // A view plugin must not replace line breaks, so anything that spans lines keeps its marks.
    const replace = (a, b, widget) => { if(b > a && b <= doc.lineAt(a).to) out.push(C.Decoration.replace(widget ? {widget} : {}).range(a, b)); };
    const mark = (a, b, cls) => { if(b > a) out.push(C.Decoration.mark({class:cls}).range(a, b)); };
    const lines = (a, b, cls) => { for(let n = a; n <= b; n++) out.push(C.Decoration.line({class:cls}).range(doc.line(n).from)); };
    const fm = frontMatterEnd(doc), fmEnd = fm ? doc.line(fm).to : -1;
    if(fm) lines(1, fm, 'cm-fm');

    // Visible ranges are split around replaced tables, so a block that touches two ranges is decorated once.
    const seen = new Set();
    for(const {from, to} of view.visibleRanges) tree.iterate({from, to, enter:n => {
      const name = n.name;
      if(name === 'Document') return;
      if(n.from <= fmEnd) return false;
      if(seen.has(name + n.from)) return;
      seen.add(name + n.from);
      if(/^(ATX|Setext)Heading\d$/.test(name)){ lines(lineNo(n.from), lineNo(n.from), 'cm-h cm-h' + name.slice(-1)); return; }
      switch(name){
        case 'HeaderMark': {
          if(isActive(n.from) || !n.node.parent || !n.node.parent.name.startsWith('ATX')) return;
          if(n.from === n.node.parent.from) replace(n.from, n.to + space(n.to));
          else replace(n.from - space(n.from - 1), n.to);
          return;
        }
        case 'FencedCode': case 'CodeBlock':
          lines(lineNo(n.from), lineNo(Math.max(n.from, n.to - 1)), 'cm-cb'); return false;
        case 'Blockquote': lines(lineNo(n.from), lineNo(Math.max(n.from, n.to - 1)), 'cm-qt'); return;
        case 'QuoteMark': if(!isActive(n.from)) replace(n.from, n.to + space(n.to)); return;
        case 'HorizontalRule':
          if(isActive(n.from)) mark(n.from, n.to, 'cm-hr'); else replace(n.from, n.to, new Mark('cm-hr-line', '')); return;
        case 'Table': return false;
        case 'EmphasisMark': case 'StrikethroughMark': if(!isActive(n.from)) replace(n.from, n.to); return;
        case 'CodeMark': if(n.node.parent.name === 'InlineCode' && !isActive(n.from)) replace(n.from, n.to); return;
        case 'InlineCode': mark(n.from, n.to, 'cm-ic'); return;
        case 'Link': {
          if(!n.node.getChild('URL')) return;
          mark(n.from, n.to, 'cm-lnk');
          const marks = n.node.getChildren('LinkMark');
          if(marks.length > 1 && !isActive(n.from) && n.to <= doc.lineAt(marks[1].from).to){
            replace(marks[0].from, marks[0].to); replace(marks[1].from, n.to);
          }
          return;
        }
        case 'Task': {
          const box = n.node.getChild('TaskMarker'), bullet = n.node.parent && n.node.parent.getChild('ListMark');
          if(!box || !bullet || isActive(n.from)) return;
          const on = /x/i.test(doc.sliceString(box.from, box.to)), end = box.to + space(box.to);
          replace(bullet.from, end, new Check(on, box.from));
          if(on) mark(end, n.to, 'cm-done');
          return;
        }
        case 'ListMark': {
          const item = n.node.parent;
          if(!(item && item.getChild('Task')) && /^[-*+]$/.test(doc.sliceString(n.from, n.to)) && !isActive(n.from))
            replace(n.from, n.to, new Mark('cm-bul', '•'));
        }
      }
    }});
    return C.Decoration.set(out, true);
  }
  const live = C.ViewPlugin.fromClass(class {
    constructor(v){ this.decorations = decorate(v); }
    update(u){
      if(u.docChanged || u.viewportChanged || u.selectionSet || u.focusChanged || C.syntaxTree(u.startState) !== C.syntaxTree(u.state))
        this.decorations = decorate(u.view);
    }
  }, {decorations:v => v.decorations});

  // ---- Tables are block widgets, which must come from a state field
  function tableDecorations(state){
    const out = [], doc = state.doc, tree = C.ensureSyntaxTree(state, doc.length, 80) || C.syntaxTree(state);
    const fm = frontMatterEnd(doc), fmEnd = fm ? doc.line(fm).to : -1;
    tree.iterate({enter:n => {
      if(n.name === 'Document') return;
      if(n.name !== 'Table') return n.name === 'Blockquote' || /List|^Item$/.test(n.name) ? false : undefined;
      const a = doc.lineAt(n.from).from, b = doc.lineAt(n.to).to;
      if(n.from > fmEnd && !state.selection.ranges.some(r => r.to >= a && r.from <= b))
        out.push(C.Decoration.replace({widget:new Table(doc.sliceString(a, b)), block:true}).range(a, b));
      return false;
    }});
    return C.Decoration.set(out, true);
  }
  const tables = C.StateField.define({
    create:tableDecorations,
    update:(d, tr) => tr.docChanged || tr.selection || C.syntaxTree(tr.startState) !== C.syntaxTree(tr.state) ? tableDecorations(tr.state) : d,
    provide:f => C.EditorView.decorations.from(f),
  });

  // ---- Mouse: check boxes, tables, Ctrl+click on links, right click
  function linkAt(pos){
    const line = view.state.doc.lineAt(pos);
    for(const m of line.text.matchAll(/\[[^\]]*\]\(([^)]+)\)/g))
      if(pos >= line.from + m.index && pos <= line.from + m.index + m[0].length) return m[1];
    return null;
  }
  const mouse = C.EditorView.domEventHandlers({
    mousedown:(e, v) => {
      if(e.button !== 0) return false;
      if(e.ctrlKey){
        const cell = e.target.closest('[data-url]'), pos = v.posAtCoords({x:e.clientX, y:e.clientY});
        const url = cell ? cell.dataset.url : pos === null ? null : linkAt(pos);
        if(url){ e.preventDefault(); post({type:'link', url}); return true; }
      }
      const check = e.target.closest('.cm-chk');
      if(check){
        e.preventDefault();
        const p = +check.dataset.pos + 1;
        v.dispatch({changes:{from:p, to:p + 1, insert:check.classList.contains('on') ? ' ' : 'x'}, userEvent:'input'});
        return true;
      }
      const table = e.target.closest('.cm-tblw');
      if(table){
        e.preventDefault();
        // Go to the source line of the clicked row (line 2 of the source is the |---| line).
        const row = e.target.closest('tr'), i = row ? row.rowIndex : 0;
        const first = v.state.doc.lineAt(v.posAtDOM(table)).number;
        v.focus();
        v.dispatch({selection:{anchor:v.state.doc.line(first + (i ? i + 1 : 0)).from}, scrollIntoView:true});
        return true;
      }
      return false;
    },
    contextmenu:e => { e.preventDefault(); post({type:'menu'}); return true; },
  });

  const t = C.tags;
  const extensions = [
    C.history(), C.drawSelection(), C.EditorView.lineWrapping, C.indentUnit.of('  '), C.EditorState.tabSize.of(4),
    C.markdown({base:C.markdownLanguage, codeLanguages:C.codeLanguages}),
    C.syntaxHighlighting(C.HighlightStyle.define([
      {tag:t.processingInstruction, class:'tk-mark'}, {tag:t.emphasis, class:'tk-em'}, {tag:t.strong, class:'tk-strong'},
      {tag:t.strikethrough, class:'tk-strike'}, {tag:t.link, class:'tk-link'}, {tag:t.url, class:'tk-url'}, {tag:t.monospace, class:'tk-code'},
      {tag:[t.keyword, t.operatorKeyword, t.controlKeyword, t.definitionKeyword], class:'tk-kw'},
      {tag:[t.string, t.special(t.string)], class:'tk-str'}, {tag:[t.number, t.bool, t.null], class:'tk-num'}, {tag:t.comment, class:'tk-cm'},
    ])),
    C.keymap.of([{key:'Tab', run:C.indentMore, shift:C.indentLess}, {key:'Mod-z', run:C.undo}, {key:'Mod-y', run:C.redo},
      {key:'Mod-Shift-z', run:C.redo}, ...C.markdownKeymap, ...C.defaultKeymap]),
    live, tables, mouse,
    C.EditorView.contentAttributes.of({spellcheck:'false', 'aria-label':'Markdown'}),
    C.EditorView.updateListener.of(u => { if(u.docChanged) post({type:'change', id:docId, text:u.state.doc.toString()}); }),
  ];

  // ---- Called from MarkdownLiveEditor.cs
  function load(id, text){
    docId = id;
    const state = C.EditorState.create({doc:text, extensions});
    if(view) view.setState(state); else view = new C.EditorView({state, parent:document.getElementById('host')});
    view.scrollDOM.scrollTop = 0;
  }
  const snapshot = () => ({id:docId, text:view.state.doc.toString()});
  const focus = () => view.focus();
  function insert(text){ view.dispatch(view.state.replaceSelection(text), {scrollIntoView:true}); view.focus(); }
  function find(query, forward){
    const re = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi');
    const hits = [...view.state.doc.toString().matchAll(re)];
    if(!hits.length) return false;
    const {from, to} = view.state.selection.main;
    const hit = forward ? hits.find(m => m.index >= to) || hits[0] : hits.findLast(m => m.index + m[0].length <= from) || hits.at(-1);
    view.dispatch({selection:{anchor:hit.index, head:hit.index + hit[0].length}, scrollIntoView:true});
    return true;
  }
  function appearance(vars){ for(const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty(k, v); if(view) view.requestMeasure(); }

  load(0, '');
  return {load, snapshot, focus, insert, find, appearance, view:() => view};
})();
window.chrome.webview.postMessage({type:'ready'});
