from store.shipping import shipping_cost


def test_free_from_fifty():
    assert shipping_cost(50.0) == 0.0
