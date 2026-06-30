class DashboardApp {
    constructor() {
        this.items = [
            { uid: 101, label: 'MacBook Pro', group: 'tech', groupText: 'Техника', priceVal: 154000 },
            { uid: 102, label: 'AirPods 3', group: 'tech', groupText: 'Техника', priceVal: 18500 },
            { uid: 103, label: 'Чистый код', group: 'books', groupText: 'Литература', priceVal: 1200 },
            { uid: 104, label: 'Алгоритмы (Кормен)', group: 'books', groupText: 'Литература', priceVal: 4500 },
            { uid: 105, label: 'Dell Monitor', group: 'tech', groupText: 'Техника', priceVal: 28900 }
        ];

        this.currentFilter = 'all';
        this.totalClicks = 0;

        // Elements
        this.tableBody = document.getElementById('grid-body');
        this.countField = document.getElementById('label-count');
        this.clicksField = document.getElementById('label-clicks');
        this.infoArea = document.getElementById('selection-box');
        
        this.init();
    }

    init() {
        this.setupButtons();
        this.updateView();
    }

    setupButtons() {
        // Navigation filters
        document.querySelectorAll('#nav-filters button').forEach(btn => {
            btn.onclick = (e) => {
                const type = e.target.getAttribute('data-type');
                this.switchFilter(type, e.target);
            };
        });

        // Clicker
        document.getElementById('increment-btn').addEventListener('click', () => {
            this.totalClicks++;
            this.clicksField.innerText = this.totalClicks;
        });
    }

    switchFilter(newType, element) {
        this.currentFilter = newType;
        document.querySelectorAll('#nav-filters button').forEach(el => el.classList.remove('active'));
        element.classList.add('active');
        this.updateView();
    }

    updateView() {
        const filtered = this.currentFilter === 'all' 
            ? this.items 
            : this.items.filter(i => i.group === this.currentFilter);

        this.tableBody.innerHTML = '';
        
        filtered.forEach(entry => {
            const tr = document.createElement('tr');
            tr.innerHTML = `
                <td>${entry.uid}</td>
                <td><b>${entry.label}</b></td>
                <td>${entry.groupText}</td>
                <td style="text-align: right">${entry.priceVal} руб.</td>
            `;
            tr.style.cursor = 'pointer';
            tr.onclick = () => this.showDetails(entry);
            this.tableBody.appendChild(tr);
        });

        this.countField.textContent = filtered.length;
    }

    showDetails(data) {
        this.infoArea.innerHTML = `
            <div class="detail-highlight">
                <strong>Выбрано:</strong> ${data.label} — <i>${data.groupText}</i>, 
                цена: <span class="price-hl">${data.priceVal} руб.</span>
            </div>
        `;
    }
}

// Start application
window.addEventListener('DOMContentLoaded', () => {
    new DashboardApp();
});
