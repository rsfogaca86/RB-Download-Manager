const api = globalThis.browser ?? chrome;
const form = document.querySelector("#send");
const auto = document.querySelector("#automatic");
const minimum = document.querySelector("#minimum");
const check = document.querySelector("#check");
const status = document.querySelector("#status");
const url = document.querySelector("#url");

async function show(message, button) {
    button.disabled = true;
    status.textContent = "Conectando…";
    status.dataset.error = "false";
    try {
        const reply = await api.runtime.sendMessage(message);
        status.textContent = reply.message;
        status.dataset.error = String(!reply.ok);
        if (reply.ok && message.command === "add") url.value = "";
    } catch {
        status.textContent = "Não foi possível conectar. Recarregue a extensão e tente novamente.";
        status.dataset.error = "true";
    } finally {
        button.disabled = false;
    }
}

async function init() {
    const settings = await api.storage.local.get({ automatic: true, minimumMiB: 0, lastMessage: "" });
    auto.checked = Boolean(settings.automatic);
    minimum.value = String(settings.minimumMiB);
    minimum.disabled = !auto.checked;
    status.textContent = settings.lastMessage ?? "";
    await api.storage.local.remove("lastMessage");
    await api.action.setBadgeText({ text: "" });
}

auto.addEventListener("change", async () => {
    minimum.disabled = !auto.checked;
    await api.storage.local.set({ automatic: auto.checked });
    if (auto.checked) await show({ command: "ping" }, check);
});
minimum.addEventListener("change", () => api.storage.local.set({ minimumMiB: Number(minimum.value) }));
check.addEventListener("click", () => show({ command: "ping" }, check));
form.addEventListener("submit", event => {
    event.preventDefault();
    void show({ command: "add", url: url.value.trim() }, form.querySelector("button"));
});
void init();
