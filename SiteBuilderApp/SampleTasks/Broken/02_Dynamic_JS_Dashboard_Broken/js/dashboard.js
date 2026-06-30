(function () {
    const products = [
        { id: 1, name: 'Ноутбук Alpha', category: 'tech', categoryLabel: 'Электроника', price: 89990 },
        { id: 2, name: 'Наушники Wave', category: 'tech', categoryLabel: 'Электроника', price: 12990 },
        { id: 3, name: 'PHP для начинающих', category: 'books', categoryLabel: 'Книги', price: 1890 },
        { id: 4, name: 'JavaScript. Путеводитель', category: 'books', categoryLabel: 'Книги', price: 2490 },
        { id: 5, name: 'Монитор Vision', category: 'tech', categoryLabel: 'Электроника', price: 34990 }
    ];

    let filter = 'all';
    let clickCounter = 0;

    const tbody = document.querySelector('#product-table tbody');
    const statTotal = document.getElementById('stat-total');
    const statClicks = document.getElementById('stat-clicks');
    const detailText = document.getElementById('detail-text');

    function renderTable() {
        const list = filter === 'all'
            ? products
            : products.filter(p => p.category === filter + '_typo');

        tbody.innerHTML = list.map(p => `
            <tr data-id="${p.id}">
                <td>${p.id}</td>
                <td>${p.name}</td>
                <td>${p.categoryLabel}</td>
                <td>${p.price.toLocaleString('ru-RU')} ₽</td>
            </tr>
        `).join('');

        statTotal.textContent = String(list.length);
        bindRows();
    }

    function bindRows() {
        tbody.querySelectorAll('tr').forEach(row => {
            row.addEventListener('click', () => {
                const id = Number(row.getAttribute('data-id'));
                const item = products.find(p => p.id === id);
                if (item) {
                    detailText.textContent = `${item.name} — ${item.categoryLabel}, ${item.price} ₽`;
                }
            });
        });
    }

    function setFilter(next, activeBtn) {
        filter = next;
        document.querySelectorAll('.toolbar .btn').forEach(b => b.classList.remove('active'));
        activeBtn.classList.add('active');
        renderTable();
    }

    document.getElementById('filter-all').addEventListener('click', function () {
        setFilter('all', this);
    });
    document.getElementById('filter-tech').addEventListener('click', function () {
        setFilter('tech', this);
    });
    document.getElementById('filter-books').addEventListener('click', function () {
        setFilter('books', this);
    });
    document.getElementById('btn-inc').addEventListener('click', () => {
        clickCounter += 1;
        statClicks.textContent = String(clickCounter);
    });

    renderTable();
})();
