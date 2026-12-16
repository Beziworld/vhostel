<?php

/**
 * Entry page of the local Adminer copy. Databases managed by Vhostel listen on a loopback
 * address only, so accounts without a password are accepted.
 */
function adminer_object()
{
    return new class extends Adminer\Adminer {
        public function login(string $login, string $password)
        {
            return true;
        }
    };
}

include __DIR__ . '/adminer.php';
