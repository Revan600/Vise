from store.discount import bulk_discount
from store.order import total


def test_nine_items_pay_full_price():
    assert bulk_discount(9) == 0.0


def test_order_of_eleven_gets_the_discount():
    assert total(2.0, 11) == 19.8
