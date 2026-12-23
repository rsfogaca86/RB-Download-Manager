// Mesmo botão no YouTube, no Cinema Livre e em players incorporados.
globalThis.rbdmButton = root => {
    const template = document.createElement("template");
    template.innerHTML = `<style>
      #trigger { display:flex;align-items:center;justify-content:center; width:39px;height:39px;
        border-radius:11px;background:#00af91;color:white;box-shadow:0 3px 12px #0005;margin-left:auto;padding:0; }
      #trigger:hover,#trigger[aria-expanded=true] {background:#006b54}
      </style>
      <button id="trigger" type="button" title="Baixar com RBDM" aria-label="Baixar com RBDM"
        aria-expanded="false" aria-controls="panel">
      <svg width="25" height="25" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.3" stroke-linecap="round" stroke-linejoin="round">
        <path d="M12 3v13m-6-6 6 6 6-6M4 21h16"/>
      </svg>
    </button>`;
    root.prepend(template.content);
};
