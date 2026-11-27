const status = document.querySelector("#status");
const downloads = document.querySelector("#downloads");
const test = document.querySelector("#test");
let revision = 0;

function showStatus(message, error = false) {
    status.textContent = message;
    status.toggleAttribute("data-error", error);
}

async function command(name, id) {
    const response = await chrome.runtime.sendMessage({ command: name, id });
    if (response?.error) throw new Error(response.error);
    return response;
}

function createButton(label, name, id) {
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = label;
    button.addEventListener("click", async () => {
        button.disabled = true;
        try {
            await command(name, id);
            await refresh();
        } catch (error) {
            showStatus(error.message, true);
        } finally {
            button.disabled = false;
        }
    });
    return button;
}

function describe(record) {
    if (record.phase === "failed") return record.message || "Fylr needs your attention.";
    if (record.phase === "moved") return record.path;
    if (record.phase === "canceled") return "Canceled";
    if (record.itemState === "interrupted") return "Interrupted. Resume the download in Arc.";
    if (record.phase === "chosen") return record.itemState === "complete"
        ? "Moving the completed download…" : "Waiting for Arc to finish downloading…";
    return "Waiting for the Fylr destination picker…";
}

function render(records) {
    downloads.replaceChildren(...records.map(record => {
        const row = document.createElement("li");
        const name = document.createElement("div");
        name.className = "filename";
        name.textContent = record.filename;
        const detail = document.createElement("p");
        detail.className = "detail";
        detail.textContent = describe(record);
        row.append(name, detail);
        if (record.phase === "failed") {
            const actions = document.createElement("div");
            actions.className = "actions";
            actions.append(
                createButton("Retry", "retry", record.id),
                createButton("Show staged file", "show", record.id)
            );
            row.append(actions);
        }
        return row;
    }));
}

async function refresh() {
    const current = ++revision;
    const snapshot = await command("status");
    if (current !== revision) return;
    render(snapshot.downloads);
    if (snapshot.connectionError) showStatus(snapshot.connectionError, true);
}

function warn(error) {
    showStatus(error.message, true);
}

test.addEventListener("click", async () => {
    test.disabled = true;
    try {
        await command("test");
        showStatus("Fylr is connected.");
    } catch (error) {
        warn(error);
    } finally {
        test.disabled = false;
    }
});

chrome.storage.onChanged.addListener(() => { void refresh().catch(warn); });
void refresh().catch(warn);
