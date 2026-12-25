const sectionTabs = document.querySelector("[data-section-tabs]");

for (const button of document.querySelectorAll("[data-workstation-dialog]")) {
    button.addEventListener("click", () => {
        document.getElementById(button.dataset.workstationDialog).showModal();
    });
}

for (const dialog of document.querySelectorAll("[data-workstation-dialog-panel]")) {
    dialog.addEventListener("click", event => {
        if (event.target !== dialog) {
            return;
        }

        const bounds = dialog.getBoundingClientRect();
        if (event.clientX < bounds.left || event.clientX > bounds.right ||
            event.clientY < bounds.top || event.clientY > bounds.bottom) {
            dialog.close();
        }
    });
}

const printFeed = document.querySelector("[data-live-print-jobs]");

if (printFeed) {
    const results = printFeed.querySelector("[data-print-feed-results]");
    const status = printFeed.querySelector("[data-print-feed-status]");
    const refreshLink = printFeed.querySelector("[data-print-feed-refresh]");
    let refreshing = false;
    let refreshTimer;

    async function refreshPrintJobs() {
        if (refreshing) {
            return;
        }

        clearTimeout(refreshTimer);
        if (document.hidden) {
            refreshTimer = setTimeout(refreshPrintJobs, 5000);
            return;
        }
        refreshing = true;
        const controller = new AbortController();
        const timeout = setTimeout(() => controller.abort(), 10000);
        try {
            const response = await fetch(printFeed.dataset.printFeedUrl, {
                cache: "no-store",
                signal: controller.signal
            });
            if (response.redirected || response.status === 401 || response.status === 403) {
                throw new Error("Print feed unavailable. Sign in again to refresh it.");
            }
            if (!response.ok || response.headers.get("X-CLMRR-Print-Feed") !== "1") {
                throw new Error("Print feed unavailable. Showing the last received jobs; retrying automatically.");
            }

            results.innerHTML = await response.text();
            status.textContent = "Live - updates every five seconds.";
            status.classList.remove("notice", "notice-error");
        } catch (error) {
            status.textContent = error instanceof Error && error.message.startsWith("Print feed")
                ? error.message
                : "Print feed connection failed or timed out. Showing the last received jobs; retrying automatically.";
            status.classList.add("notice", "notice-error");
        } finally {
            clearTimeout(timeout);
            refreshing = false;
            refreshTimer = setTimeout(refreshPrintJobs, 5000);
        }
    }

    refreshLink.addEventListener("click", event => {
        event.preventDefault();
        refreshPrintJobs();
    });
    document.addEventListener("visibilitychange", () => {
        if (!document.hidden) {
            refreshPrintJobs();
        }
    });
    refreshPrintJobs();
}

if (sectionTabs) {
    const links = Array.from(sectionTabs.querySelectorAll("a"));
    const panels = Array.from(document.querySelectorAll("[data-section-panel]"));

    function showSection() {
        const selected = panels.find(panel => `#${panel.id}` === window.location.hash) ?? panels[0];

        for (const panel of panels) {
            panel.hidden = panel !== selected;
        }

        for (const link of links) {
            if (link.hash === `#${selected.id}`) {
                link.setAttribute("aria-current", "true");
            } else {
                link.removeAttribute("aria-current");
            }
        }
    }

    for (const panel of panels) {
        for (const form of panel.querySelectorAll("form")) {
            form.addEventListener("submit", () => {
                const action = new URL(form.action, window.location.href);
                action.hash = panel.id;
                form.action = action.href;
            });
        }
    }

    window.addEventListener("hashchange", showSection);
    showSection();
}

const terrainNames = {
    ".": "floor",
    w: "wall",
    f: "furniture",
    d: "door",
    t: "table",
    r: "round-table",
    k: "desk",
    c: "chair",
    b: "bench",
    s: "shelf",
    p: "plant",
    g: "window",
    x: "stairs"
};

const labelEditor = document.querySelector("[data-map-label-editor]");

if (labelEditor) {
    const map = document.querySelector('[data-room-map="edit"]');
    const select = labelEditor.querySelector("[data-label-select]");
    const fields = {
        text: labelEditor.querySelector("[data-label-text]"),
        column: labelEditor.querySelector("[data-label-column]"),
        row: labelEditor.querySelector("[data-label-row]"),
        width: labelEditor.querySelector("[data-label-width]"),
        height: labelEditor.querySelector("[data-label-height]")
    };

    function previewLabel() {
        map.querySelector("[data-label-preview]")?.remove();
        for (const label of map.querySelectorAll("[data-map-label-id]")) {
            label.hidden = false;
        }

        const column = Number(fields.column.value) - 1;
        const row = Number(fields.row.value) - 1;
        const columns = Number(fields.column.max);
        const rows = Number(fields.row.max);
        fields.width.max = String(column >= 0 && column < columns ? columns - column : columns);
        fields.height.max = String(row >= 0 && row < rows ? rows - row : rows);
        if (!Object.values(fields).every(field => field.validity.valid) || !fields.text.value.trim()) {
            return;
        }

        for (const label of map.querySelectorAll("[data-map-label-id]")) {
            label.hidden = label.dataset.mapLabelId === select.value;
        }
        const preview = document.createElement("span");
        const width = Number(fields.width.value);
        const height = Number(fields.height.value);
        preview.className = `map-area-label map-label-width-${width} map-label-height-${height}`;
        preview.dataset.labelPreview = "";
        preview.textContent = fields.text.value.trim();
        map.querySelector(`[data-index="${row * columns + column}"]`).append(preview);
    }

    select.addEventListener("change", () => {
        const option = select.selectedOptions[0];
        if (!select.value) {
            fields.text.value = "";
            fields.column.value = "";
            fields.row.value = "";
            fields.width.value = "4";
            fields.height.value = "1";
        } else {
            for (const [name, field] of Object.entries(fields)) {
                field.value = option.dataset[name];
            }
        }
        previewLabel();
    });
    labelEditor.addEventListener("input", previewLabel);
}

function enableMapNavigation(map) {
    const cells = Array.from(map.querySelectorAll("[data-map-cell]"));
    const first = cells.find(cell => !cell.disabled);

    for (const cell of cells) {
        cell.tabIndex = cell === first ? 0 : -1;
    }

    map.addEventListener("keydown", event => {
        const offsets = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -20, ArrowDown: 20 };
        const offset = offsets[event.key];
        const current = event.target.closest("[data-map-cell]");
        if (!offset || !current) {
            return;
        }

        event.preventDefault();
        let index = Number(current.dataset.index);
        while (true) {
            const next = index + offset;
            if (next < 0 || next >= cells.length ||
                (Math.abs(offset) === 1 && Math.floor(next / 20) !== Math.floor(index / 20))) {
                return;
            }
            index = next;
            if (!cells[index].disabled) {
                current.tabIndex = -1;
                cells[index].tabIndex = 0;
                cells[index].focus();
                return;
            }
        }
    });

    map.addEventListener("focusin", event => {
        const cell = event.target.closest("[data-map-cell]");
        if (!cell) {
            return;
        }
        for (const item of cells) {
            item.tabIndex = item === cell ? 0 : -1;
        }
    });
}

for (const map of document.querySelectorAll(".room-map-interactive")) {
    enableMapNavigation(map);
}

for (const form of document.querySelectorAll("[data-map-editor]")) {
    const map = form.querySelector('[data-room-map="edit"]');
    const input = form.querySelector("[data-map-value]");
    const message = form.querySelector("[data-map-message]");
    const cells = input.value.split("");
    const terrainClasses = Object.values(terrainNames).map(name => `terrain-${name}`);
    input.disabled = false;

    function paint(cell) {
        const tool = form.querySelector('input[name="tool"]:checked').value;
        if (tool === "label") {
            const column = labelEditor.querySelector("[data-label-column]");
            column.value = cell.dataset.column;
            labelEditor.querySelector("[data-label-row]").value = cell.dataset.row;
            column.dispatchEvent(new Event("input", { bubbles: true }));
            message.textContent = `Text block starts at column ${cell.dataset.column}, row ${cell.dataset.row}. Enter its text and save the block.`;
            labelEditor.querySelector("[data-label-text]").focus();
            return;
        }
        if (cell.dataset.workstationName && ![".", "f", "t", "r", "k"].includes(tool)) {
            message.textContent = "Move the workstation before drawing fixtures or furniture that cannot hold it.";
            return;
        }

        cells[Number(cell.dataset.index)] = tool;
        input.value = cells.join("");
        cell.classList.remove(...terrainClasses);
        cell.classList.add(`terrain-${terrainNames[tool]}`);
        cell.dataset.terrain = tool;
        let label = `Row ${cell.dataset.row}, column ${cell.dataset.column}: ${terrainNames[tool]}`;
        if (cell.dataset.workstationName) {
            label += `, ${cell.dataset.workstationName}`;
        }
        cell.setAttribute("aria-label", label);
        message.textContent = `Drew ${terrainNames[tool]} at row ${cell.dataset.row}, column ${cell.dataset.column}.`;
    }

    map.addEventListener("pointerdown", event => {
        const cell = event.target.closest("[data-map-cell]");
        if (cell && event.button === 0 && event.pointerType !== "touch" &&
            form.querySelector('input[name="tool"]:checked').value !== "label") {
            paint(cell);
        }
    });
    map.addEventListener("click", event => {
        const cell = event.target.closest("[data-map-cell]");
        if (cell) {
            paint(cell);
        }
    });
    map.addEventListener("pointerover", event => {
        const cell = event.target.closest("[data-map-cell]");
        if (cell && event.buttons === 1 && form.querySelector('input[name="tool"]:checked').value !== "label") {
            paint(cell);
        }
    });
}

for (const form of document.querySelectorAll("[data-map-placement]")) {
    const column = form.querySelector("[data-map-column]");
    const row = form.querySelector("[data-map-row]");
    const roomSelect = form.querySelector("[data-map-room-select]");
    const previews = Array.from(form.querySelectorAll("[data-placement-room]"));
    const message = form.querySelector("[data-placement-message]");

    function updatePreviews() {
        for (const preview of previews) {
            preview.hidden = preview.dataset.placementRoom !== roomSelect.value;
            if (!preview.hidden) {
                preview.open = true;
            }
        }
    }

    function updateSelection() {
        for (const cell of form.querySelectorAll('[data-room-map="place"] [data-map-cell]')) {
            const map = cell.closest("[data-room-map]");
            const matchesRoom = !roomSelect || map.dataset.roomId === roomSelect.value;
            cell.classList.toggle("map-cell-selected", matchesRoom &&
                cell.dataset.column === column.value && cell.dataset.row === row.value);
        }
    }

    if (roomSelect) {
        roomSelect.addEventListener("change", () => {
            column.value = "";
            row.value = "";
            updatePreviews();
            updateSelection();
        });
        updatePreviews();
    }

    form.addEventListener("click", event => {
        const cell = event.target.closest('[data-room-map="place"] [data-map-cell]');
        if (!cell || cell.disabled) {
            return;
        }
        column.value = cell.dataset.column;
        row.value = cell.dataset.row;
        updateSelection();
        message.textContent = `Selected row ${row.value}, column ${column.value}.`;
    });
    column.addEventListener("input", updateSelection);
    row.addEventListener("input", updateSelection);
    updateSelection();
}
