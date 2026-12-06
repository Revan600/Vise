from store.config import load_rates


def vat_rate(path, country):
    rates = load_rates(path)
    return rates[country]
