-- Site Builder IDE — тестовая база для проверки PHP + MariaDB
-- Импорт: Adminer в приложении или: mysql -u root < sitebuilder_test.sql

CREATE DATABASE IF NOT EXISTS sitebuilder_test
  CHARACTER SET utf8mb4
  COLLATE utf8mb4_unicode_ci;

USE sitebuilder_test;

DROP TABLE IF EXISTS products;
DROP TABLE IF EXISTS categories;

CREATE TABLE categories (
  id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
  slug VARCHAR(32) NOT NULL UNIQUE,
  title VARCHAR(100) NOT NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE products (
  id INT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
  category_id INT UNSIGNED NOT NULL,
  name VARCHAR(120) NOT NULL,
  description VARCHAR(255) NOT NULL DEFAULT '',
  price DECIMAL(10, 2) NOT NULL,
  stock INT NOT NULL DEFAULT 0,
  is_active TINYINT(1) NOT NULL DEFAULT 1,
  created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT fk_products_category FOREIGN KEY (category_id) REFERENCES categories(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

INSERT INTO categories (slug, title) VALUES
  ('electronics', 'Электроника'),
  ('books', 'Книги'),
  ('home', 'Для дома');

INSERT INTO products (category_id, name, description, price, stock, is_active) VALUES
  (1, 'Ноутбук Alpha 15', '15.6", 16 ГБ RAM, SSD 512 ГБ', 89990.00, 8, 1),
  (1, 'Наушники Wave X', 'Беспроводные, шумоподавление', 12990.00, 24, 1),
  (1, 'Монитор Vision 27', 'IPS, 144 Гц, 27 дюймов', 34990.00, 11, 1),
  (2, 'PHP для начинающих', 'Учебник по веб-разработке', 1890.00, 40, 1),
  (2, 'JavaScript. Подробный путеводитель', 'Современный ES2020+', 2490.00, 35, 1),
  (2, 'Базы данных. Практикум', 'SQL и проектирование', 2190.00, 28, 1),
  (3, 'Кружка «Кодер»', 'Керамика, 350 мл', 590.00, 50, 1),
  (3, 'Лампа настольная Flex', 'LED, 3 режима яркости', 3290.00, 15, 1),
  (3, 'Коврик для мыши XL', 'Ткань, нескользящее основание', 890.00, 60, 1);
